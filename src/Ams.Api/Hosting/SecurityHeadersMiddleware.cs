namespace Ams.Api.Hosting;

/// <summary>
/// Security headers for everything the API itself answers (the public site and the panel get theirs from Astro and Caddy).
/// JSON, files and errors: <c>default-src 'none'</c>. The few server-rendered HTML pages (payment simulator, development
/// admin sign-in) only have a static inline <c>&lt;style&gt;</c> and no script, so they get <c>style-src 'unsafe-inline'</c> and
/// no script source at all. The Hangfire dashboard (read-only, board role) needs its own inline script and styles.
/// </summary>
internal sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    internal const string JsonPolicy = "default-src 'none'; frame-ancestors 'none'; base-uri 'none'";

    internal const string HtmlPagePolicy =
        "default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'";

    internal const string DashboardPolicy =
        "default-src 'self'; script-src 'self' 'unsafe-inline'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; " +
        "font-src 'self' data:; object-src 'none'; base-uri 'self'; frame-ancestors 'none'";

    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(static state =>
        {
            var http = (HttpContext)state;
            var headers = http.Response.Headers;
            headers.XContentTypeOptions = "nosniff";
            if (!headers.ContainsKey("Content-Security-Policy"))
            {
                headers.ContentSecurityPolicy = PolicyFor(http);
            }

            if (!headers.ContainsKey("Referrer-Policy"))
            {
                headers["Referrer-Policy"] = "no-referrer";
            }

            return Task.CompletedTask;
        }, context);
        return next(context);
    }

    private static string PolicyFor(HttpContext http)
    {
        if (http.Request.Path.StartsWithSegments(HangfireSetup.DashboardPath, StringComparison.OrdinalIgnoreCase))
        {
            return DashboardPolicy;
        }

        var contentType = http.Response.ContentType;
        return contentType is not null && contentType.StartsWith("text/html", StringComparison.OrdinalIgnoreCase)
            ? HtmlPagePolicy
            : JsonPolicy;
    }
}
