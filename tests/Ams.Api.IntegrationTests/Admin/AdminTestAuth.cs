using Ams.Api.IntegrationTests.Infrastructure;
using System.Net;
using System.Text.RegularExpressions;
using Ams.SharedKernel.Security;

namespace Ams.Api.IntegrationTests.Admin;

/// <summary>
/// Signs a test <see cref="ApiClient"/> in to the admin panel through the real dev login form
/// (<c>/api/dev/admin-login</c>, enabled for the whole fixture by <c>AdminAuth__DevLogin=true</c>), then fetches the admin CSRF token,
/// so later requests can use <c>client.GetAsync/PostAsync/PutAsync</c> against <c>/api/admin/**</c> as usual.
/// </summary>
public static partial class AdminTestAuth
{
    [GeneratedRegex("name=\"(?<name>[^\"]+)\" value=\"(?<value>[^\"]+)\"")]
    private static partial Regex HiddenField();

    /// <summary>Signs in with <paramref name="role"/> (<c>board</c> by default) and returns the admin e-mail used.</summary>
    public static async Task<string> SignInAsync(ApiClient client, string role = AdminAuth.RoleBoard, string? email = null, string name = "Admin de pruebas")
    {
        ArgumentNullException.ThrowIfNull(client);
        email ??= $"admin{Guid.NewGuid():N}@example.test";

        var page = await client.SendAsync(HttpMethod.Get, "/api/dev/admin-login", csrf: false);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var field = HiddenField().Match(await page.Content.ReadAsStringAsync());
        Assert.True(field.Success, "antiforgery field missing in the dev login form");

        var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            [WebUtility.HtmlDecode(field.Groups["name"].Value)] = WebUtility.HtmlDecode(field.Groups["value"].Value),
            ["email"] = email,
            ["name"] = name,
            ["role"] = role,
        });
        var login = await client.SendAsync(HttpMethod.Post, "/api/dev/admin-login", csrf: false, content: form);
        Assert.Equal(HttpStatusCode.SeeOther, login.StatusCode);

        await RefreshCsrfAsync(client);
        return email;
    }

    /// <summary>Fetches the antiforgery token bound to the admin principal (needed for POST/PUT/DELETE).</summary>
    public static async Task RefreshCsrfAsync(ApiClient client)
    {
        var response = await client.SendAsync(HttpMethod.Get, "/api/admin/csrf", csrf: false);
        response.EnsureSuccessStatusCode();
        client.SetCsrfToken((await ApiClient.JsonAsync(response)).GetProperty("token").GetString()!);
    }
}
