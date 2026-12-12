using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Ams.Audit.Infrastructure;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Ams.Audit;

/// <summary>
/// B12, board only: <c>GET /api/admin/legal-records</c> (no content), <c>POST /{id}/reveal</c> and <c>POST /export</c>
/// (both with a reason and <c>recent_auth</c>; audited). Never cached.
/// </summary>
internal static class LegalRecordEndpoints
{
    private static readonly JsonSerializerOptions ExportJson = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/admin/legal-records")
            .RequireAuthorization(AdminAuth.PolicyBoard)
            .AddEndpointFilter(static (context, next) =>
            {
                context.HttpContext.Response.Headers.CacheControl = "private, no-store";
                return next(context);
            })
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);

        group.MapGet("", async (LegalRecordService service, CancellationToken ct) => TypedResults.Ok(await service.ListAsync(ct)))
            .Produces<IReadOnlyList<LegalRecordItem>>();
        group.MapPost("/{id:guid}/reveal", Reveal).RequireAuthorization(AdminAuth.PolicyRecentAuth)
            .Produces<LegalRecordDetail>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        group.MapPost("/export", Export).RequireAuthorization(AdminAuth.PolicyRecentAuth)
            .Produces(StatusCodes.Status200OK, null, "application/json").ProducesProblem(StatusCodes.Status400BadRequest);
        return endpoints;
    }

    private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult ReasonRequired() =>
        TypedResults.Problem(
            title: "Indica el motivo (entre 3 y 200 caracteres).",
            statusCode: StatusCodes.Status400BadRequest,
            extensions: new Dictionary<string, object?> { ["code"] = "reason_required" });

    private static async Task<IResult> Reveal(Guid id, LegalRecordRevealBody? body, LegalRecordService service, CancellationToken ct)
    {
        if (LegalRecordService.CleanReason(body?.Reason) is not { } reason)
        {
            return ReasonRequired();
        }

        return await service.RevealAsync(id, reason, ct) is { } detail
            ? TypedResults.Ok(detail)
            : TypedResults.Problem(
                title: "No se ha encontrado el registro.",
                statusCode: StatusCodes.Status404NotFound,
                extensions: new Dictionary<string, object?> { ["code"] = "not_found" });
    }

    private static async Task<IResult> Export(LegalRecordRevealBody? body, ClaimsPrincipal user, LegalRecordService service, CancellationToken ct)
    {
        if (LegalRecordService.CleanReason(body?.Reason) is not { } reason)
        {
            return ReasonRequired();
        }

        var export = await service.ExportAsync(reason, user.FindFirstValue(AdminAuth.ClaimEmail), ct);
        var name = "registros-legales-" + export.GeneratedAt.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture) + ".json";
        return TypedResults.File(JsonSerializer.SerializeToUtf8Bytes(export, ExportJson), "application/json", name);
    }
}
