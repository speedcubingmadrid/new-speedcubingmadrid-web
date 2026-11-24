using System.Reflection;
using Ams.SharedKernel.Configuration;
using Microsoft.Extensions.Options;

namespace Ams.Api.Hosting;

internal static class SystemEndpoints
{
    public sealed record SystemInfo(string Version, string Mode, string CommitSha);

    public static IEndpointRouteBuilder MapSystemEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/system");
        group.MapGet("/info", (IOptions<AppOptions> app) => TypedResults.Ok(new SystemInfo(
            Version(),
            app.Value.Mode.ToString(),
            app.Value.CommitSha)));
        return endpoints;
    }

    private static string Version()
    {
        var informational = typeof(SystemEndpoints).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
        var plus = informational.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? informational[..plus] : informational;
    }
}
