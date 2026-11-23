using System.Net;
using System.Security.Cryptography;
using System.Text;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Identity.Infrastructure;
using Ams.Messaging.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests;

/// <summary>The "it was not me" link of the alert e-mails: one-time, hashed, 24 h, no state change on GET, works signed out.</summary>
[Collection(ApiTestGroup.Name)]
public class CloseSessionsTests(ApiFixture fixture)
{
    private AuthHost Host => AuthHost.Shared(fixture);

    private static string Hash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string LinkIn(EmailMessage message)
    {
        var line = message.TextBody.Split('\n').Select(l => l.Trim()).First(l => l.Contains("/cerrar-sesiones?token=", StringComparison.Ordinal));
        return line[line.IndexOf("http", StringComparison.Ordinal)..];
    }

    /// <summary>Two live sessions on two devices; the second one triggers the new-device alert. Returns both clients and the token of that alert.</summary>
    private async Task<(ApiClient First, ApiClient Second, string Email, string Token)> TwoDevicesAsync()
    {
        var email = await Host.RegisteredEmailAsync();
        var first = Host.NewClient();
        await first.SignInAsync(email);
        var second = Host.NewClient();
        await second.SignInAsync(email);
        var alert = (await Host.Mail.WaitAsync(email, 2)).Single(m => m.Subject.Contains("Nuevo acceso", StringComparison.Ordinal));
        return (first, second, email, CapturingEmailTransport.TokenFrom(alert));
    }

    [Fact]
    public async Task The_new_device_alert_links_to_the_confirmation_page_with_a_token_that_is_stored_hashed()
    {
        var (first, second, email, token) = await TwoDevicesAsync();
        using var _ = first;
        using var __ = second;

        var alert = (await Host.Mail.WaitAsync(email, 2)).Single(m => m.Subject.Contains("Nuevo acceso", StringComparison.Ordinal));
        Assert.StartsWith("https://localhost/cerrar-sesiones?token=", LinkIn(alert), StringComparison.Ordinal);
        Assert.Contains("/cerrar-sesiones?token=", alert.HtmlBody, StringComparison.Ordinal);

        await using var scope = Host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var row = await db.EmailTokens.AsNoTracking().SingleAsync(t => t.TokenHash == Hash(token));
        Assert.Equal(EmailTokenPurpose.CloseSessions, row.Purpose);
        Assert.Null(row.UsedAt);
        Assert.InRange((row.ExpiresAt - row.CreatedAt).TotalHours, 23.99, 24.01);
        Assert.False(await db.EmailTokens.AnyAsync(t => t.TokenHash == token));
    }

    [Fact]
    public async Task A_get_changes_nothing_and_a_post_revokes_every_session_without_being_signed_in()
    {
        var (first, second, email, token) = await TwoDevicesAsync();
        using var _ = first;
        using var __ = second;
        using var anonymous = Host.NewClient();

        // GET (what a mail scanner or a prefetch does) is not an action: the API has no GET route for it and the token stays valid.
        var get = await anonymous.GetAsync("/api/auth/close-sessions?token=" + Uri.EscapeDataString(token));
        Assert.True(get.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotFound);
        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await second.GetAsync("/api/me")).StatusCode);

        var post = await anonymous.PostAsync("/api/auth/close-sessions", new { token }, csrf: false);
        Assert.Equal(HttpStatusCode.OK, post.StatusCode);
        Assert.Equal("sessions_closed", (await ApiClient.JsonAsync(post)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await first.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/me")).StatusCode);

        await using var scope = Host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var accountId = await db.Credentials.Where(c => c.UserName == email).Select(c => c.AccountId).SingleAsync();
        Assert.False(await db.Sessions.AnyAsync(s => s.AccountId == accountId && s.RevokedAt == null));

        // The password still works: only the sessions were closed.
        using var again = Host.NewClient();
        await again.SignInAsync(email);
    }

    [Fact]
    public async Task The_token_is_single_use()
    {
        var (first, second, _, token) = await TwoDevicesAsync();
        using var _1 = first;
        using var _2 = second;
        using var anonymous = Host.NewClient();

        Assert.Equal(HttpStatusCode.OK, (await anonymous.PostAsync("/api/auth/close-sessions", new { token }, csrf: false)).StatusCode);
        var replay = await anonymous.PostAsync("/api/auth/close-sessions", new { token }, csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
        Assert.Equal("invalid_token", (await ApiClient.JsonAsync(replay)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task An_expired_token_is_rejected_and_revokes_nothing()
    {
        var (first, second, _, token) = await TwoDevicesAsync();
        using var _1 = first;
        using var _2 = second;
        await using (var scope = Host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var hash = Hash(token);
            await db.EmailTokens.Where(t => t.TokenHash == hash).ExecuteUpdateAsync(set => set.SetProperty(t => t.ExpiresAt, DateTimeOffset.UtcNow.AddMinutes(-1)));
        }

        using var anonymous = Host.NewClient();
        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsync("/api/auth/close-sessions", new { token }, csrf: false)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await first.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task Unknown_tokens_and_tokens_of_other_purposes_are_rejected()
    {
        var email = await Host.RegisteredEmailAsync();
        using var anonymous = Host.NewClient();
        await anonymous.PostAsync("/api/auth/forgot-password", new { email });
        var reset = CapturingEmailTransport.TokenFrom((await Host.Mail.WaitAsync(email, 2)).Single(m => m.Subject.Contains("Restablece", StringComparison.Ordinal)));

        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsync("/api/auth/close-sessions", new { token = reset }, csrf: false)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsync("/api/auth/close-sessions", new { token = "does-not-exist" }, csrf: false)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.PostAsync("/api/auth/close-sessions", new { token = "" }, csrf: false)).StatusCode);

        // And the other way round: a close-sessions token cannot reset a password.
        var (first, second, _, token) = await TwoDevicesAsync();
        using var _1 = first;
        using var _2 = second;
        var wrong = await anonymous.PostAsync("/api/auth/reset-password", new { token, newPassword = "a perfectly fine passphrase" }, csrf: false);
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
    }

    [Fact]
    public async Task The_password_changed_alert_carries_a_link_that_also_closes_the_session_that_changed_it()
    {
        var email = await Host.RegisteredEmailAsync();
        using var client = Host.NewClient();
        await client.SignInAsync(email);
        var changed = await client.PutAsync("/api/me/password", new { currentPassword = AuthHost.Password, newPassword = "another perfectly fine passphrase" });
        Assert.Equal(HttpStatusCode.NoContent, changed.StatusCode);

        var alert = (await Host.Mail.WaitAsync(email, 2)).Single(m => m.Subject.Contains("contraseña de AMS ha cambiado", StringComparison.Ordinal));
        var token = CapturingEmailTransport.TokenFrom(alert);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me")).StatusCode);

        using var anonymous = Host.NewClient();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.PostAsync("/api/auth/close-sessions", new { token }, csrf: false)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task The_email_changed_alert_carries_a_close_sessions_link()
    {
        var email = await Host.RegisteredEmailAsync();
        using var client = Host.NewClient();
        await client.SignInAsync(email);
        var newEmail = AuthHost.NewEmail();
        Assert.Equal(HttpStatusCode.Accepted, (await client.PutAsync("/api/me/email", new { newEmail, password = AuthHost.Password })).StatusCode);
        var confirm = CapturingEmailTransport.TokenFrom((await Host.Mail.WaitAsync(newEmail)).Single());
        using var anonymous = Host.NewClient();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.PostAsync("/api/auth/confirm-email", new { token = confirm }, csrf: false)).StatusCode);

        var alert = (await Host.Mail.WaitAsync(email, 3)).Single(m => m.Subject.Contains("correo de acceso de tu cuenta de AMS ha cambiado", StringComparison.Ordinal));
        Assert.Contains("/cerrar-sesiones?token=", alert.TextBody, StringComparison.Ordinal);
        Assert.Contains("/cerrar-sesiones?token=", alert.HtmlBody, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_endpoint_is_rate_limited_per_client_ip()
    {
        using var host = new AuthHost(fixture, authIpPerMinute: 3);
        using var client = host.NewClient();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            statuses.Add((await client.PostAsync("/api/auth/close-sessions", new { token = "x" }, csrf: false)).StatusCode);
        }

        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests], statuses);
    }
}
