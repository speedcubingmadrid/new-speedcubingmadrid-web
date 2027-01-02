using System.Net;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests.Privacy;

/// <summary>
/// M5 "API projection by role": the content-editor role reaches no member data. The endpoint list is read from the routing
/// table of the running host (not hard-coded), so a new <c>/api/admin/**</c> endpoint is checked automatically.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class AdminDataAccessTests(ApiFixture fixture)
{
    /// <summary>The only admin endpoints a content editor may call: the session of the panel itself (no member data).</summary>
    private static readonly HashSet<string> ContentEditorRoutes =
    [
        "GET /api/admin/me",
        "GET /api/admin/csrf",
        "POST /api/admin/logout",
        "POST /api/admin/reauth",
    ];

    /// <summary>
    /// Content management (phase 3): content editors and the board. No member data: galleries hold photos and Drive file
    /// names only (D-090). Every route under it must use the content editor policy.
    /// </summary>
    private const string ContentPrefix = "/api/admin/galleries";

    private static bool IsContent(string key) => key.Split(' ')[1].StartsWith(ContentPrefix, StringComparison.Ordinal);

    private PrivacyHost Host => PrivacyHost.Default(fixture);

    private sealed record Route(string Method, string Pattern, IReadOnlyList<string?> Policies, bool Anonymous)
    {
        public string Key => $"{Method} {Pattern}";

        public string Url => System.Text.RegularExpressions.Regex.Replace(Pattern, @"\{[^}]+\}", Guid.NewGuid().ToString());
    }

    private List<Route> AdminRoutes()
    {
        var routes = new List<Route>();
        foreach (var endpoint in Host.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>())
        {
            var pattern = endpoint.RoutePattern.RawText ?? string.Empty;
            if (!pattern.StartsWith("/api/admin", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["GET"];
            var policies = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Select(a => a.Policy).ToList();
            var anonymous = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null;
            routes.AddRange(methods.Select(m => new Route(m.ToUpperInvariant(), pattern, policies, anonymous)));
        }

        return routes;
    }

    [Fact]
    public void Every_admin_endpoint_requires_the_board_policy_except_the_panel_session_and_content_ones()
    {
        var routes = AdminRoutes();

        Assert.True(routes.Count >= 25, $"expected the admin API to be discovered, found {routes.Count} routes");
        Assert.Contains(routes, r => r.Key == "POST /api/admin/members/export");
        Assert.Contains(routes, r => r.Key == "POST /api/admin/privacy/accounts/{id:guid}/erase");
        foreach (var route in routes)
        {
            Assert.False(route.Anonymous, $"{route.Key} allows anonymous access");
            if (ContentEditorRoutes.Contains(route.Key) || IsContent(route.Key))
            {
                Assert.Contains(AdminAuth.PolicyContentEditor, route.Policies);
                continue;
            }

            Assert.True(
                route.Policies.Contains(AdminAuth.PolicyBoard) || route.Policies.Contains(AdminAuth.PolicyRecentAuth),
                $"{route.Key} is not restricted to the board (policies: {string.Join(',', route.Policies)})");
            Assert.DoesNotContain(AdminAuth.PolicyContentEditor, route.Policies);
        }
    }

    [Fact]
    public void Sensitive_actions_also_require_a_recent_authentication()
    {
        var routes = AdminRoutes();

        foreach (var key in new[]
        {
            "POST /api/admin/members/export",
            "POST /api/admin/members/{id:guid}/reveal",
            "POST /api/admin/people/{id:guid}/reveal",
            "POST /api/admin/privacy/accounts/{id:guid}/erase",
            "POST /api/admin/legal-records/{id:guid}/reveal",
            "POST /api/admin/legal-records/export",
        })
        {
            Assert.Contains(routes, r => r.Key == key && r.Policies.Contains(AdminAuth.PolicyRecentAuth));
        }
    }

    [Fact]
    public async Task A_content_editor_gets_403_from_every_other_admin_endpoint_and_anonymous_callers_401()
    {
        var routes = AdminRoutes().Where(r => !ContentEditorRoutes.Contains(r.Key)).ToList();
        Assert.Contains(routes, r => IsContent(r.Key));
        using var editor = await Host.AdminAsync(AdminAuth.RoleContentEditor);
        using var anonymous = Host.NewClient();

        foreach (var route in routes)
        {
            var url = route.Url;
            var body = route.Method == "GET" ? null : new { };
            if (!IsContent(route.Key))
            {
                var forEditor = await editor.SendAsync(new HttpMethod(route.Method), url, body);
                Assert.True(forEditor.StatusCode == HttpStatusCode.Forbidden, $"{route.Key}: a content editor got {(int)forEditor.StatusCode}");
            }

            var forAnonymous = await anonymous.SendAsync(new HttpMethod(route.Method), url, body, csrf: false);
            Assert.True(forAnonymous.StatusCode == HttpStatusCode.Unauthorized, $"{route.Key}: an anonymous caller got {(int)forAnonymous.StatusCode}");
        }
    }

    [Fact]
    public async Task A_content_editor_has_no_way_into_the_member_area_or_the_job_dashboard()
    {
        using var editor = await Host.AdminAsync(AdminAuth.RoleContentEditor);

        // The admin cookie is not a member session: the member-only endpoints do not know it.
        foreach (var url in new[] { "/api/me", "/api/me/profile", "/api/me/export", "/api/me/consents", "/api/members/documents" })
        {
            var response = await editor.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.Unauthorized, $"{url}: got {(int)response.StatusCode}");
        }

        var dashboard = await editor.GetAsync("/admin/hangfire");
        Assert.NotEqual(HttpStatusCode.OK, dashboard.StatusCode);
    }
}
