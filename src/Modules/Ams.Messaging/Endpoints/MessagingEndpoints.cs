using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Ams.Messaging.Endpoints;

internal static class MessagingEndpoints
{
    public const string RoutePrefix = "/api/messaging";

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        // Endpoints are added by the milestone tasks that need them.
        _ = endpoints.MapGroup(RoutePrefix);
        endpoints.MapContact();
        return endpoints;
    }
}
