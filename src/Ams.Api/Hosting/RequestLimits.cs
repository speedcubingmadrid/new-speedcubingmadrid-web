namespace Ams.Api.Hosting;

internal static class RequestLimits
{
    /// <summary>Default request body limit (1 MiB). The member-document upload raises its own limit per request (D-050).</summary>
    public const long DefaultMaxBodyBytes = 1024 * 1024;

    public static WebApplicationBuilder AddApiRequestLimits(this WebApplicationBuilder builder)
    {
        builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = DefaultMaxBodyBytes);
        return builder;
    }
}
