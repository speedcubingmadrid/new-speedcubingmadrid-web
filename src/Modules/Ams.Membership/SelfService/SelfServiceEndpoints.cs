using Ams.Membership.Join;
using Ams.SharedKernel.Auditing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Membership.SelfService;

internal sealed record CancelResponse(DateTimeOffset? EndsAt);

internal sealed record ReactivateResponse(DateTimeOffset? RenewsAt);

/// <summary>
/// <c>POST /api/membership/cancel</c> and <c>POST /api/membership/reactivate</c>: the signed-in member manages their own
/// subscription. The CSRF header is enforced by the Identity pipeline; responses are never cached.
/// </summary>
internal static class SelfServiceEndpoints
{
    public static IServiceCollection AddSelfService(IServiceCollection services)
    {
        services.AddScoped<SubscriptionSelfService>();
        return services;
    }

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/membership").RequireAuthorization().AddEndpointFilter(JoinEndpoints.NoStoreFilter);
        group.MapPost("/cancel", Cancel);
        group.MapPost("/reactivate", Reactivate);
        return endpoints;
    }

    internal static Guid? Subject(ICurrentUser user) => user.AccountId is { } real ? user.ActingAsId ?? real : null;

    private static async Task<IResult> Cancel(ICurrentUser user, SubscriptionSelfService service, CancellationToken ct)
    {
        if (Subject(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var result = await service.CancelAsync(accountId, ct);
        return result.IsOk ? TypedResults.Ok(new CancelResponse(result.Date)) : JoinEndpoints.Problem(result.Status, result.Code!, result.Title!);
    }

    private static async Task<IResult> Reactivate(ICurrentUser user, SubscriptionSelfService service, CancellationToken ct)
    {
        if (Subject(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var result = await service.ReactivateAsync(accountId, ct);
        return result.IsOk ? TypedResults.Ok(new ReactivateResponse(result.Date)) : JoinEndpoints.Problem(result.Status, result.Code!, result.Title!);
    }
}
