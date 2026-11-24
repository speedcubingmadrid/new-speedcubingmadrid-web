using Ams.Audit.Contracts;
using Ams.SharedKernel.Paging;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Ams.Audit;

/// <summary>Admin read endpoints of the audit log (board only).</summary>
internal static class AuditEndpoints
{
    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var admin = endpoints.MapGroup("/api/admin").RequireAuthorization(AdminAuth.PolicyBoard);

        // "Historial" tab of the member file: every audit row (and sensitive-access row) whose entity id is the account.
        admin.MapGet("/people/{id:guid}/history", async (Guid id, int? page, int? pageSize, IAuditApi audit, CancellationToken ct) =>
            TypedResults.Ok(await audit.GetForEntityAsync(
                id.ToString(),
                new PagedQuery(page ?? 1, pageSize ?? PagedQuery.DefaultPageSize),
                ct)))
            .Produces<PagedResult<AuditEntryDto>>()
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        return endpoints;
    }
}
