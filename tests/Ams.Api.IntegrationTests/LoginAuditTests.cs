using System.Net;
using Ams.Api.IntegrationTests.Admin;
using Ams.Api.IntegrationTests.Infrastructure;
using Npgsql;

namespace Ams.Api.IntegrationTests;

/// <summary>Audit rows read by the board alert job: failed logins, lockouts and admin sign-ins (no e-mails, IPs or free text).</summary>
[Collection(ApiTestGroup.Name)]
public class LoginAuditTests(ApiFixture fixture)
{
    private AuthHost Host => AuthHost.Shared(fixture);

    private async Task<long> CountAsync(string where, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT count(*) FROM audit.audit_log WHERE " + where, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (long)(await command.ExecuteScalarAsync())!;
    }

    private async Task<Guid> AccountIdAsync(string email)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT account_id FROM identity.credentials WHERE login_email = @e", connection);
        command.Parameters.AddWithValue("e", email);
        return (Guid)(await command.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Failed_logins_are_audited_with_the_account_id_and_unknown_emails_without_one_and_the_lockout_once()
    {
        var email = await Host.RegisteredEmailAsync();
        var id = (await AccountIdAsync(email)).ToString();
        using var client = Host.NewClient();

        for (var i = 0; i < 5; i++)
        {
            string? altcha = i >= 3 ? await client.SolveAltchaAsync() : null;
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.LoginAsync(email, "wrong password 1", altcha: altcha)).StatusCode);
        }

        Assert.Equal(5, await CountAsync("action = 'auth.login_failed' AND entity_id = @id", ("id", id)));
        Assert.Equal(1, await CountAsync("action = 'auth.locked_out' AND entity_id = @id", ("id", id)));
        // A locked account keeps failing generically; the extra attempt is a failure but not a second lockout.
        await client.LoginAsync(email, AuthHost.Password, altcha: await client.SolveAltchaAsync());
        Assert.Equal(1, await CountAsync("action = 'auth.locked_out' AND entity_id = @id", ("id", id)));

        var unknown = AuthHost.NewEmail();
        var before = await CountAsync("action = 'auth.login_failed' AND entity_id IS NULL");
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.LoginAsync(unknown, "whatever whatever")).StatusCode);
        Assert.Equal(before + 1, await CountAsync("action = 'auth.login_failed' AND entity_id IS NULL"));
        Assert.Equal(0, await CountAsync("action IN ('auth.login_failed', 'auth.locked_out') AND (data::text LIKE '%@%' OR data::text LIKE '%.%.%.%')"));
    }

    [Fact]
    public async Task An_admin_sign_in_is_audited_and_the_first_one_is_flagged()
    {
        using var client = Host.NewClient();
        var email = await AdminTestAuth.SignInAsync(client, email: await Host.RegisteredEmailAsync());
        Assert.Equal(1, await CountAsync("action = 'admin.login' AND actor_email = @e AND data->>'firstLogin' = 'true'", ("e", email)));

        using var again = Host.NewClient();
        await AdminTestAuth.SignInAsync(again, email: email);
        Assert.Equal(1, await CountAsync("action = 'admin.login' AND actor_email = @e AND data->>'firstLogin' = 'false'", ("e", email)));
    }
}
