using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Ams.Content.Endpoints;

internal static class ContentEndpoints
{
    public const string RoutePrefix = "/api/content";

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        // Endpoints are added by the milestone tasks that need them.
        _ = endpoints.MapGroup(RoutePrefix);
        return endpoints;
    }
}
