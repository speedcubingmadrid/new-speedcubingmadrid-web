using System.Security.Claims;
using Ams.Membership.Join;
using Ams.SharedKernel.Paging;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Membership.Admin;

/// <summary>Validation of the list/export filters shared by both endpoints.</summary>
internal static class AdminFilters
{
    /// <summary>Error code of an invalid filter, or null.</summary>
    public static string? Validate(string? state, string? origin)
    {
        if (state is not null && !MemberDirectory.States.Contains(state))
        {
            return "state_invalid";
        }

        return origin is not null && !MemberDirectory.Origins.Contains(origin) ? "origin_invalid" : null;
    }
}

/// <summary>
/// Membership side of the admin API (M4): list, dashboard, file, reveal, historical since, manual membership, termination,
/// resend welcome and export. Everything needs the <c>board</c> policy (reveal and export: <c>recent_auth</c>), is never cached,
/// and mutations carry the CSRF header (same antiforgery as the public API).
/// </summary>
internal static class AdminMemberEndpoints
{
    public static IServiceCollection AddMembershipAdmin(IServiceCollection services)
    {
        services.AddScoped<MemberDirectory>();
        services.AddScoped<MemberFileService>();
        services.AddScoped<MemberCommands>();
        services.AddScoped<MemberExportService>();
        services.AddScoped<VatReportService>();
        services.AddScoped<DriveExport>();
        return services;
    }

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/api/admin")
            .RequireAuthorization(AdminAuth.PolicyBoard)
            .AddEndpointFilter(JoinEndpoints.NoStoreFilter)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        // The response metadata feeds the OpenAPI document that the panel's types are generated from (D-059).
        admin.MapGet("/dashboard", async (MemberDirectory directory, CancellationToken ct) => TypedResults.Ok(await directory.DashboardAsync(ct)));
        admin.MapGet("/members", List).Produces<PagedResult<MemberListItem>>().ProducesProblem(StatusCodes.Status400BadRequest);

        var members = admin.MapGroup("/members");
        members.MapGet("/{id:guid}", GetFile).Produces<MemberFileResponse>().ProducesProblem(StatusCodes.Status404NotFound);
        members.MapPut("/{id:guid}/historical-since", HistoricalSince)
            .Produces<HistoricalSinceResponse>().ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        members.MapPost("/{id:guid}/manual-membership", ManualMembership)
            .Produces<ManualMembershipResponse>().ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        members.MapPost("/{id:guid}/terminate", Terminate)
            .Produces<TerminateResponse>().ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        members.MapPost("/{id:guid}/resend-welcome", ResendWelcome)
            .Produces<ResendWelcomeResponse>().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        members.MapPost("/{id:guid}/reveal", Reveal).RequireAuthorization(AdminAuth.PolicyRecentAuth)
            .Produces<RevealResponse>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        members.MapPost("/export", Export).RequireAuthorization(AdminAuth.PolicyRecentAuth)
            .Produces(StatusCodes.Status200OK, null, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "text/csv")
            .ProducesProblem(StatusCodes.Status400BadRequest);

        // Phase 1 VAT report: JSON for the panel, file export (with the payer NIF only with a reason) under recent_auth.
        var reports = admin.MapGroup("/reports");
        reports.MapGet("/vat", VatReport).Produces<VatReportResponse>().ProducesProblem(StatusCodes.Status400BadRequest);
        reports.MapPost("/vat/export", VatExport).RequireAuthorization(AdminAuth.PolicyRecentAuth)
            .Produces(StatusCodes.Status200OK, null, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "text/csv")
            .ProducesProblem(StatusCodes.Status400BadRequest);

        // "Guardar en Drive": the same exports as a Google Sheet in the board's Drive folder (phase 1).
        members.MapPost("/export/drive", (ExportBody body, ClaimsPrincipal user, DriveExport drive, CancellationToken ct) => DriveResult(drive.MembersAsync(body, ActorOf(user), ct)))
            .RequireAuthorization(AdminAuth.PolicyRecentAuth).Produces<DriveExportResponse>().ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status502BadGateway);
        reports.MapPost("/vat/export/drive", (VatExportBody body, ClaimsPrincipal user, DriveExport drive, CancellationToken ct) => DriveResult(drive.VatAsync(body, ActorOf(user), ct)))
            .RequireAuthorization(AdminAuth.PolicyRecentAuth).Produces<DriveExportResponse>().ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status502BadGateway);
        return endpoints;
    }

    private static async Task<IResult> DriveResult(Task<AdminResult<DriveExportResponse>> work) => Respond(await work);

    internal static AdminActor ActorOf(ClaimsPrincipal user) =>
        new(user.FindFirstValue(AdminAuth.ClaimEmail), Guid.TryParse(user.FindFirstValue(AdminAuth.ClaimAccountId), out var id) ? id : null);

    private static IResult Respond<T>(AdminResult<T> result) =>
        result.Error is { } e ? JoinEndpoints.Problem(e.Status, e.Code, e.Title) : TypedResults.Ok(result.Value);

    private static async Task<IResult> List(
        MemberDirectory directory,
        string? state,
        string? origin,
        bool? minor,
        DateOnly? joinedFrom,
        DateOnly? joinedTo,
        string? q,
        int? page,
        int? pageSize,
        CancellationToken ct)
    {
        if (AdminFilters.Validate(state, origin) is { } code)
        {
            return JoinEndpoints.Problem(400, code, "Filtro no válido.");
        }

        var paging = new PagedQuery(page ?? 1, pageSize ?? PagedQuery.DefaultPageSize);
        var found = await directory.QueryAsync(new MemberFilter(state, origin, minor, joinedFrom, joinedTo, q), ct);
        var items = found
            .Skip(paging.Skip)
            .Take(paging.SafePageSize)
            .Select(f => new MemberListItem(
                f.Row.AccountId,
                f.Person.FirstName,
                f.Person.LastName,
                f.Person.Username,
                f.Person.Email,
                Status.StatusEndpoints.StateName(f.Row.State),
                f.Row.MemberSince,
                f.Row.MemberUntil,
                f.Row.RenewsAutomatically,
                f.Person.Age?.IsMinor ?? false,
                f.Row.Origin))
            .ToList();
        return TypedResults.Ok(PagedResult.Create(items, paging, found.Count));
    }

    /// <summary>404 when the account does not exist or was never a member (no period, no payment): the panel reads it as "never a member".</summary>
    private static async Task<IResult> GetFile(Guid id, MemberFileService files, Identity.Contracts.IIdentityApi identity, CancellationToken ct)
    {
        if (await identity.GetContactAsync(id, ct) is null)
        {
            return JoinEndpoints.Problem(404, "not_found", "No encontrado.");
        }

        var file = await files.GetAsync(id, ct);
        return file.Periods.Count == 0 && file.Payments.Count == 0
            ? JoinEndpoints.Problem(404, "not_a_member", "Nunca ha sido socio.")
            : TypedResults.Ok(file);
    }

    private static async Task<IResult> Reveal(Guid id, RevealBody body, MemberFileService files, CancellationToken ct) =>
        Respond(await files.RevealAsync(id, body, ct));

    private static async Task<IResult> HistoricalSince(Guid id, HistoricalSinceBody body, ClaimsPrincipal user, MemberCommands commands, CancellationToken ct) =>
        Respond(await commands.SetHistoricalSinceAsync(id, body, ActorOf(user), ct));

    private static async Task<IResult> ManualMembership(Guid id, ManualMembershipBody body, ClaimsPrincipal user, MemberCommands commands, CancellationToken ct) =>
        Respond(await commands.GrantManualAsync(id, body, ActorOf(user), ct));

    private static async Task<IResult> Terminate(Guid id, TerminateBody body, ClaimsPrincipal user, MemberCommands commands, CancellationToken ct) =>
        Respond(await commands.TerminateAsync(id, body, ActorOf(user), ct));

    private static async Task<IResult> ResendWelcome(Guid id, ClaimsPrincipal user, MemberCommands commands, CancellationToken ct) =>
        Respond(await commands.ResendWelcomeAsync(id, ActorOf(user), ct));

    private static async Task<IResult> Export(ExportBody body, ClaimsPrincipal user, MemberExportService export, CancellationToken ct)
    {
        var result = await export.PrepareAsync(body, ActorOf(user), "download", ct);
        if (result.Error is { } e)
        {
            return JoinEndpoints.Problem(e.Status, e.Code, e.Title);
        }

        var plan = result.Value!;
        return Results.Stream(
            stream => MemberExportService.WriteAsync(plan, stream, ct),
            plan.ContentType,
            plan.FileName);
    }

    private static async Task<IResult> VatReport(int year, int? quarter, VatReportService reports, CancellationToken ct)
    {
        if (VatReportService.Validate(year, quarter) is { } error)
        {
            return JoinEndpoints.Problem(400, error, "Periodo no válido.");
        }

        return TypedResults.Ok(await reports.BuildAsync(year, quarter, ct));
    }

    private static async Task<IResult> VatExport(VatExportBody body, ClaimsPrincipal user, VatReportService reports, CancellationToken ct)
    {
        var result = await reports.PrepareExportAsync(body, ActorOf(user), "download", ct);
        if (result.Error is { } e)
        {
            return JoinEndpoints.Problem(e.Status, e.Code, e.Title);
        }

        var plan = result.Value!;
        return Results.Stream(stream => VatReportService.WriteAsync(plan, stream, ct), plan.ContentType, plan.FileName);
    }
}
