using System.Net;
using System.Text.Json;
using Ams.Api.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests;

/// <summary>CORS stays closed, API security headers, and errors never leak internals (M5 application checklist).</summary>
[Collection(ApiTestGroup.Name)]
public class SecurityHeadersTests(ApiFixture fixture)
{
    private const string Secret = "internal-secret-detail-4711";

    private HttpClient Client() => fixture.Factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("https://localhost")]
    [InlineData("null")]
    public async Task Cross_origin_requests_never_get_cors_headers(string origin)
    {
        using var client = Client();

        using var simple = new HttpRequestMessage(HttpMethod.Get, "/api/system/info");
        simple.Headers.Add("Origin", origin);
        using var simpleResponse = await client.SendAsync(simple);
        Assert.False(simpleResponse.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.False(simpleResponse.Headers.Contains("Access-Control-Allow-Credentials"));

        using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/me");
        preflight.Headers.Add("Origin", origin);
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "content-type");
        using var preflightResponse = await client.SendAsync(preflight);
        Assert.False(preflightResponse.Headers.Contains("Access-Control-Allow-Origin"));
        Assert.False(preflightResponse.Headers.Contains("Access-Control-Allow-Methods"));
    }

    [Fact]
    public void Every_admin_endpoint_requires_authorization()
    {
        var endpoints = fixture.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/admin", StringComparison.OrdinalIgnoreCase) == true)
            .ToList();

        Assert.NotEmpty(endpoints);
        var open = endpoints
            .Where(e => e.Metadata.GetMetadata<IAllowAnonymous>() is not null || e.Metadata.GetOrderedMetadata<IAuthorizeData>().Count == 0)
            .Select(e => e.RoutePattern.RawText)
            .ToList();
        Assert.Empty(open);
    }

    [Fact]
    public async Task Json_responses_carry_a_locked_down_csp_and_nosniff()
    {
        using var client = Client();
        using var response = await client.GetAsync("/api/system/info");

        Assert.Equal("default-src 'none'; frame-ancestors 'none'; base-uri 'none'", response.Headers.GetValues("Content-Security-Policy").Single());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
    }

    [Fact]
    public async Task Error_responses_also_carry_the_headers()
    {
        using var client = Client();
        using var response = await client.GetAsync("/api/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Contains("default-src 'none'", response.Headers.GetValues("Content-Security-Policy").Single(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Server_rendered_html_pages_get_a_script_free_csp()
    {
        using var client = Client();
        using var response = await client.GetAsync("/api/dev/admin-login");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        var csp = response.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Equal("default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'", csp);
        Assert.DoesNotContain("script-src", csp, StringComparison.Ordinal);
        var html = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("<script", html, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("Development")]
    [InlineData("Production")]
    public async Task Unhandled_exceptions_become_a_generic_problem_without_internals(string environment)
    {
        var keys = Path.Combine(Path.GetTempPath(), "ams-it-keys-" + Guid.NewGuid().ToString("N"));
        using var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("DataProtection:KeysPath", keys);
            builder.ConfigureServices(services =>
            {
                services.RemoveOutboxDispatcher();
                services.AddSingleton<IStartupFilter>(new ThrowingEndpointFilter());
            });
        });
        try
        {
            using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false });
            using var response = await client.GetAsync("/boom");
            var raw = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
            var body = JsonDocument.Parse(raw).RootElement;
            Assert.Equal(500, body.GetProperty("status").GetInt32());
            Assert.Equal("An unexpected error occurred.", body.GetProperty("title").GetString());
            Assert.True(body.TryGetProperty("correlationId", out _));
            Assert.False(body.TryGetProperty("exception", out _));
            Assert.False(body.TryGetProperty("stackTrace", out _));
            Assert.DoesNotContain(Secret, raw, StringComparison.Ordinal);
            Assert.DoesNotContain("   at ", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("InvalidOperationException", raw, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(keys))
            {
                Directory.Delete(keys, recursive: true);
            }
        }
    }

    /// <summary>Appends a middleware after the application pipeline (and so after the exception handler) that always throws on /boom.</summary>
    private sealed class ThrowingEndpointFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            next(app);
            app.Use((context, pipeline) =>
                context.Request.Path == "/boom" ? throw new InvalidOperationException(Secret) : pipeline(context));
        };
    }
}
