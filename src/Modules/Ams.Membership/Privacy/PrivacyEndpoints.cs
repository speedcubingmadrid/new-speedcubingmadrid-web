using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using Ams.Identity.Contracts;
using Ams.Membership.Admin;
using Ams.Membership.Contracts;
using Ams.Membership.Infrastructure;
using Ams.Membership.Join;
using Ams.Membership.Status;
using Ams.Pdf;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Ams.Membership.Privacy;

/// <summary>
/// Data-protection endpoints (M5): <c>GET /api/me/export</c> (JSON or PDF), <c>POST|GET /api/me/deletion-request</c>, and for the
/// board <c>GET /api/admin/deletion-requests</c>, <c>GET .../{id}</c> (reads the reason: logged), <c>POST .../{id}/resolve</c> and
/// <c>POST /api/admin/privacy/accounts/{id}/erase</c> (recent authentication + typed confirmation). Never cached.
/// </summary>
internal static class PrivacyEndpoints
{
    public const string ExportRateLimitPolicy = "privacy-export";

    private static readonly JsonSerializerOptions ExportJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static IServiceCollection AddPrivacy(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<PrivacyOptions>(configuration.GetSection(PrivacyOptions.SectionName));
        services.AddRateLimiter(o => o.AddPolicy(ExportRateLimitPolicy, http =>
        {
            var account = http.RequestServices.GetRequiredService<ICurrentUser>().AccountId;
            return RateLimitPartition.GetFixedWindowLimiter(
                "privacy-export:" + (account?.ToString() ?? http.Connection.RemoteIpAddress?.ToString() ?? "unknown"),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(1, http.RequestServices.GetRequiredService<IOptions<PrivacyOptions>>().Value.ExportPerHour),
                    Window = TimeSpan.FromHours(1),
                    QueueLimit = 0,
                });
        }));
        services.AddPdf();
        services.AddScoped<PersonalDataExportService>();
        services.AddScoped<DeletionRequestService>();
        services.AddScoped<AccountErasureService>();
        services.AddScoped<RetentionService>();
        services.AddScoped<IPrivacyJobs>(sp => sp.GetRequiredService<RetentionService>());
        return services;
    }

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/api/me").RequireAuthorization().AddEndpointFilter(JoinEndpoints.NoStoreFilter);
        me.MapGet("/export", Export).RequireRateLimiting(ExportRateLimitPolicy).RequireOwnAccount();
        me.MapPost("/deletion-request", CreateDeletionRequest).RequireOwnAccount();
        me.MapGet("/deletion-request", GetMyDeletionRequest).RequireOwnAccount();

        var admin = endpoints.MapGroup("/api/admin")
            .RequireAuthorization(AdminAuth.PolicyBoard)
            .AddEndpointFilter(JoinEndpoints.NoStoreFilter);
        // The response metadata feeds the OpenAPI document that the panel's types are generated from (D-059).
        var requests = admin.MapGroup("/deletion-requests")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        requests.MapGet(string.Empty, ListRequests).Produces<IReadOnlyList<DeletionRequestItem>>().ProducesProblem(StatusCodes.Status400BadRequest);
        requests.MapGet("/{id:guid}", GetRequest).Produces<DeletionRequestDetail>().ProducesProblem(StatusCodes.Status404NotFound);
        requests.MapPost("/{id:guid}/resolve", ResolveRequest)
            .Produces<ResolveRequestResponse>().ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        admin.MapPost("/privacy/accounts/{id:guid}/erase", EraseAccount).RequireAuthorization(AdminAuth.PolicyRecentAuth)
            .Produces<EraseAccountResponse>().ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden);
        return endpoints;
    }

    // ---- member side ----

    private static async Task<IResult> Export(
        string? format,
        ICurrentUser user,
        PersonalDataExportService export,
        IAuditLog audit,
        IStructuredPdfRenderer pdf,
        TimeProvider time,
        CancellationToken ct)
    {
        if (user.AccountId is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var kind = format?.Trim().ToLowerInvariant() ?? "json";
        if (kind is not ("json" or "pdf"))
        {
            return JoinEndpoints.Problem(400, "format_invalid", "El formato debe ser json o pdf.");
        }

        var data = await export.BuildAsync(accountId, ct);
        if (data is null)
        {
            return JoinEndpoints.Problem(404, "not_found", "No encontrado.");
        }

        await audit.RecordAsync("account.data_exported", "account", accountId.ToString(), new { format = kind }, ct);
        var stamp = time.GetUtcNow().ToString("yyyyMMdd-HHmm", System.Globalization.CultureInfo.InvariantCulture);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(data, ExportJson);
        if (kind == "json")
        {
            return TypedResults.File(bytes, "application/json; charset=utf-8", $"mis-datos-{stamp}.json");
        }

        using var document = JsonDocument.Parse(bytes);
        return TypedResults.File(PersonalDataPdf.Render(pdf, document.RootElement), "application/pdf", $"mis-datos-{stamp}.pdf");
    }

    private static async Task<IResult> CreateDeletionRequest(DeletionRequestBody? body, ICurrentUser user, DeletionRequestService service, CancellationToken ct)
    {
        if (user.AccountId is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var reason = body?.Reason?.Trim();
        if (reason is { Length: > DeletionRequestService.ReasonMax })
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["reason"] = ["too_long"] });
        }

        var (outcome, request) = await service.CreateAsync(accountId, reason, ct);
        return outcome switch
        {
            DeletionRequestOutcome.Created => TypedResults.Json(
                new MyDeletionRequestResponse(DeletionRequestValues.StatusOpen, request!.Id, request.RequestedAt),
                statusCode: StatusCodes.Status202Accepted),
            DeletionRequestOutcome.AlreadyOpen => JoinEndpoints.Problem(409, "already_requested", "Ya tienes una solicitud de borrado en curso."),
            _ => JoinEndpoints.Problem(404, "not_found", "No encontrado."),
        };
    }

    private static async Task<IResult> GetMyDeletionRequest(ICurrentUser user, DeletionRequestService service, CancellationToken ct)
    {
        if (user.AccountId is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var open = await service.OpenOfAsync(accountId, ct);
        return TypedResults.Ok(open is null
            ? new MyDeletionRequestResponse("none", null, null)
            : new MyDeletionRequestResponse(open.Status, open.Id, open.RequestedAt));
    }

    // ---- board side ----

    private static async Task<IResult> ListRequests(string? status, DeletionRequestService service, CancellationToken ct)
    {
        var filter = status?.Trim().ToLowerInvariant() ?? DeletionRequestValues.StatusOpen;
        if (filter is not ("open" or "handled" or "all"))
        {
            return JoinEndpoints.Problem(400, "status_invalid", "Filtro no válido.");
        }

        return TypedResults.Ok(await service.ListAsync(filter, ct));
    }

    private static async Task<IResult> GetRequest(Guid id, DeletionRequestService service, ISensitiveAccessLog sensitiveLog, CancellationToken ct)
    {
        var detail = await service.GetAsync(id, ct);
        if (detail is null)
        {
            return JoinEndpoints.Problem(404, "not_found", "No encontrado.");
        }

        if (detail.Reason is not null)
        {
            await sensitiveLog.ViewedAsync("deletion_request", id.ToString(), "Lectura del motivo de una solicitud de borrado", ct);
        }

        return TypedResults.Ok(detail);
    }

    private static async Task<IResult> ResolveRequest(Guid id, ResolveRequestBody? body, ClaimsPrincipal user, DeletionRequestService service, CancellationToken ct)
    {
        var outcome = body?.Outcome?.Trim().ToLowerInvariant();
        if (outcome is not (DeletionRequestValues.OutcomeRejected or DeletionRequestValues.OutcomeHandled))
        {
            return JoinEndpoints.Problem(400, "outcome_invalid", "El resultado debe ser rejected o handled (para borrar, usa el borrado de la cuenta).");
        }

        if (body?.Note is { Length: > DeletionRequestService.NoteMax })
        {
            return JoinEndpoints.Problem(400, "note_too_long", "La nota es demasiado larga.");
        }

        return await service.ResolveAsync(id, outcome, body?.Note, AdminMemberEndpoints.ActorOf(user).Email, ct) switch
        {
            null => JoinEndpoints.Problem(404, "not_found", "No encontrado."),
            false => JoinEndpoints.Problem(409, "not_open", "La solicitud ya estaba resuelta."),
            true => TypedResults.Ok(new ResolveRequestResponse(DeletionRequestValues.StatusHandled, outcome)),
        };
    }

    /// <summary>
    /// Erases an account: needs a recent authentication, the typed confirmation (the account's user name) and a reason. Refused
    /// while the person is a member (terminate the membership first) and for the admin's own linked account.
    /// </summary>
    private static async Task<IResult> EraseAccount(
        Guid id,
        EraseAccountBody? body,
        ClaimsPrincipal user,
        IIdentityApi identity,
        MembershipStateReader reader,
        AccountErasureService erasure,
        DeletionRequestService requests,
        CancellationToken ct)
    {
        var reason = body?.Reason?.Trim();
        if (reason is null || reason.Length is < 3 or > 200)
        {
            return JoinEndpoints.Problem(400, "reason_required", "Indica el motivo (entre 3 y 200 caracteres).");
        }

        var people = await identity.GetPeopleAsync([id], ct);
        if (!people.TryGetValue(id, out var person))
        {
            return JoinEndpoints.Problem(404, "not_found", "No encontrado.");
        }

        if (!string.Equals(body?.Confirm?.Trim(), person.Username, StringComparison.Ordinal))
        {
            return JoinEndpoints.Problem(400, "confirmation_mismatch", "Escribe el nombre de usuario de la cuenta para confirmar el borrado.");
        }

        var actor = AdminMemberEndpoints.ActorOf(user);
        if (actor.AccountId == id)
        {
            return JoinEndpoints.Problem(409, "cannot_erase_self", "No puedes borrar tu propia cuenta desde el panel.");
        }

        var snapshot = await reader.ReadAsync(id, ct);
        if (snapshot.IsMember || SelfService.SubscriptionSelfService.IsLive(snapshot.Subscription))
        {
            return JoinEndpoints.Problem(409, "membership_active", "La persona sigue siendo socia o tiene una suscripción activa: da de baja la cuota antes de borrar la cuenta.");
        }

        // Close an open request first: its resolution is audited, then the erasure deletes the request row with the rest.
        await requests.CloseForErasedAccountAsync(id, actor.Email, ct);
        var report = await erasure.EraseAsync(id, ErasureSources.Admin, reason, ct);
        return TypedResults.Ok(new EraseAccountResponse(
            report.Identity == IdentityErasureOutcome.Erased, report.PaymentsDeleted, report.MailRowsDeleted, report.MemberRowDeleted, report.LegalRecordId is not null));
    }
}
