using Ams.Api.IntegrationTests.Infrastructure;
using System.Net;
using System.Text.Json;
using Ams.SharedKernel.Security;
using Npgsql;

namespace Ams.Api.IntegrationTests.Admin;

[Collection(ApiTestGroup.Name)]
public class AdminRolesTests(ApiFixture fixture)
{
    private static readonly string[] Board = ["board"];
    private static readonly string[] BothRoles = ["board", "content_editor"];
    private static readonly string[] EditorOnly = ["content_editor"];
    private static readonly string[] Unknown = ["root"];

    private static async Task<Guid> FindIdAsync(ApiClient admin, string email)
    {
        var json = await ApiClient.JsonAsync(await admin.GetAsync("/api/admin/people?q=" + Uri.EscapeDataString(email)));
        return json.GetProperty("items")[0].GetProperty("accountId").GetGuid();
    }

    private static string[] Roles(JsonElement element) =>
        [.. element.GetProperty("roles").EnumerateArray().Select(r => r.GetString()!)];

    private async Task<string?> ScalarAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (await command.ExecuteScalarAsync())?.ToString();
    }

    [Fact]
    public async Task Board_sets_roles_which_show_in_the_file_the_list_and_api_me_and_the_change_is_audited()
    {
        var host = AuthHost.Shared(fixture);
        var email = await host.RegisteredEmailAsync();
        using var admin = host.NewClient();
        await AdminTestAuth.SignInAsync(admin);
        var id = await FindIdAsync(admin, email);

        using var member = host.NewClient();
        await member.SignInAsync(email);
        var before = await ApiClient.JsonAsync(await member.GetAsync("/api/me"));
        Assert.Empty(Roles(before));
        Assert.False(before.GetProperty("showAdminPanel").GetBoolean());

        var put = await admin.PutAsync($"/api/admin/people/{id}/roles", new { roles = BothRoles });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(BothRoles, Roles(await ApiClient.JsonAsync(put)));

        Assert.Equal(BothRoles, Roles(await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/people/{id}"))));
        var list = await ApiClient.JsonAsync(await admin.GetAsync("/api/admin/people?q=" + Uri.EscapeDataString(email)));
        Assert.Equal(BothRoles, Roles(list.GetProperty("items")[0]));

        var after = await ApiClient.JsonAsync(await member.GetAsync("/api/me"));
        Assert.Equal(BothRoles, Roles(after));
        Assert.True(after.GetProperty("showAdminPanel").GetBoolean());
        Assert.True((await ApiClient.JsonAsync(await member.GetAsync("/api/auth/session"))).GetProperty("showAdminPanel").GetBoolean());

        var removed = await admin.PutAsync($"/api/admin/people/{id}/roles", new { roles = EditorOnly });
        Assert.Equal(EditorOnly, Roles(await ApiClient.JsonAsync(removed)));
        // D-054: content editors do not get the button, only the board.
        Assert.False((await ApiClient.JsonAsync(await member.GetAsync("/api/me"))).GetProperty("showAdminPanel").GetBoolean());
        await admin.PutAsync($"/api/admin/people/{id}/roles", new { roles = Array.Empty<string>() });
        Assert.False((await ApiClient.JsonAsync(await member.GetAsync("/api/me"))).GetProperty("showAdminPanel").GetBoolean());

        var count = await ScalarAsync(
            "SELECT count(*) FROM audit.audit_log WHERE action = 'identity.person.roles_changed' AND entity_id = @id AND actor_email LIKE '%@example.test' AND data::text NOT LIKE '%@%'",
            ("id", id.ToString()));
        Assert.Equal("3", count);
    }

    [Fact]
    public async Task Roles_endpoint_needs_board_csrf_valid_roles_and_an_existing_person()
    {
        var host = AuthHost.Shared(fixture);
        var email = await host.RegisteredEmailAsync();
        using var admin = host.NewClient();
        await AdminTestAuth.SignInAsync(admin);
        var id = await FindIdAsync(admin, email);

        using var editor = host.NewClient();
        await AdminTestAuth.SignInAsync(editor, AdminAuth.RoleContentEditor);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.PutAsync($"/api/admin/people/{id}/roles", new { roles = Board })).StatusCode);

        using var anonymous = host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PutAsync($"/api/admin/people/{id}/roles", new { roles = Board }, csrf: false)).StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await admin.PutAsync($"/api/admin/people/{id}/roles", new { roles = Board }, csrf: false)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync($"/api/admin/people/{id}/roles", new { roles = Unknown })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync($"/api/admin/people/{id}/roles", new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PutAsync($"/api/admin/people/{Guid.NewGuid()}/roles", new { roles = Board })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PutAsync($"/api/admin/people/{id}/roles", new { roles = Board, version = "1" })).StatusCode);
    }

    [Fact]
    public async Task A_board_member_cannot_remove_their_own_board_role()
    {
        var host = AuthHost.Shared(fixture);
        var email = await host.RegisteredEmailAsync();
        using var admin = host.NewClient();
        await AdminTestAuth.SignInAsync(admin, AdminAuth.RoleBoard, email);
        var id = await FindIdAsync(admin, email);

        var self = await admin.PutAsync($"/api/admin/people/{id}/roles", new { roles = EditorOnly });
        Assert.Equal(HttpStatusCode.Conflict, self.StatusCode);
        Assert.Equal("cannot_remove_own_board_role", (await ApiClient.JsonAsync(self)).GetProperty("code").GetString());

        // Keeping board (adding another role) is fine, and another board member can remove it.
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsync($"/api/admin/people/{id}/roles", new { roles = BothRoles })).StatusCode);
        using var other = host.NewClient();
        await AdminTestAuth.SignInAsync(other);
        Assert.Equal(HttpStatusCode.OK, (await other.PutAsync($"/api/admin/people/{id}/roles", new { roles = EditorOnly })).StatusCode);
    }

    [Fact]
    public async Task Admin_sign_in_with_a_matching_member_email_grants_the_role_and_never_removes_any()
    {
        var host = AuthHost.Shared(fixture);
        var email = await host.RegisteredEmailAsync();
        using var admin = host.NewClient();
        await AdminTestAuth.SignInAsync(admin, AdminAuth.RoleContentEditor, email);
        using var lookup = host.NewClient();
        await AdminTestAuth.SignInAsync(lookup);
        var id = await FindIdAsync(lookup, email);
        Assert.Equal(EditorOnly, Roles(await ApiClient.JsonAsync(await lookup.GetAsync($"/api/admin/people/{id}"))));
        Assert.Equal("admin_login", await ScalarAsync("SELECT source FROM identity.account_roles WHERE account_id = @id", ("id", id)));

        // A later board sign-in adds board; content_editor stays (no automatic removal).
        using var again = host.NewClient();
        await AdminTestAuth.SignInAsync(again, AdminAuth.RoleBoard, email);
        Assert.Equal(BothRoles, Roles(await ApiClient.JsonAsync(await again.GetAsync($"/api/admin/people/{id}"))));
    }

    [Fact]
    public async Task Admin_sign_in_without_a_matching_member_grants_nothing()
    {
        var host = AuthHost.Shared(fixture);
        var email = await host.RegisteredEmailAsync();
        var before = await ScalarAsync("SELECT count(*) FROM identity.account_roles WHERE account_id IS NOT NULL");
        using var admin = host.NewClient();
        await AdminTestAuth.SignInAsync(admin);
        Assert.Equal(before, await ScalarAsync("SELECT count(*) FROM identity.account_roles WHERE account_id IS NOT NULL"));
        var id = await FindIdAsync(admin, email);
        Assert.Empty(Roles(await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/people/{id}"))));
    }
}
