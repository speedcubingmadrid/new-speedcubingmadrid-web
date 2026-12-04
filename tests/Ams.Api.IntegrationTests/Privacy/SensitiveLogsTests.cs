#pragma warning disable CA1861 // inline arrays in request bodies are fine
using System.Globalization;
using System.Net;
using System.Text;
using Ams.Api.IntegrationTests.Admin;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Identity.Contracts;
using Ams.Membership.Contracts;
using Ams.Messaging.Contracts;
using Ams.Stripe;
using Ams.Stripe.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Serilog.Core;
using Serilog.Events;

namespace Ams.Api.IntegrationTests.Privacy;

/// <summary>Serilog sink that keeps every event as text (message, all properties, exception) for the assertions.</summary>
internal sealed class CapturingLogSink : ILogEventSink
{
    private readonly Lock _gate = new();
    private readonly List<string> _events = [];

    public void Emit(LogEvent logEvent)
    {
        ArgumentNullException.ThrowIfNull(logEvent);
        var text = new StringBuilder(logEvent.RenderMessage(CultureInfo.InvariantCulture));
        foreach (var (name, value) in logEvent.Properties)
        {
            text.Append(' ').Append(name).Append('=').Append(value.ToString());
        }

        if (logEvent.Exception is { } exception)
        {
            text.Append(' ').Append(exception);
        }

        lock (_gate)
        {
            _events.Add(text.ToString());
        }
    }

    public IReadOnlyList<string> Events
    {
        get
        {
            lock (_gate)
            {
                return [.. _events];
            }
        }
    }
}

/// <summary>
/// M5 "no sensitive data in logs": runs flows that handle NIF, phone, birth date, guardian data, passwords, tokens and
/// payer data with every log level on (application, ASP.NET, EF Core commands), and asserts none of the test values appears
/// in any captured log event.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class SensitiveLogsTests(ApiFixture fixture)
{
    private const string Nif = "12345678Z";
    private const string GuardianNif = "X1234567L";
    private const string Phone = "611222333";
    private const string GuardianPhone = "644555666";
    private const string Password = "Contrasena-Centinela-7731";
    private const string NewPassword = "Otra-Contrasena-Centinela-9942";

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    [Fact]
    public async Task No_sensitive_value_reaches_the_logs_during_the_data_flows()
    {
        var sink = new CapturingLogSink();
        var mail = new CapturingEmailTransport();
        var fake = new FakeStripeGateway { CheckoutBaseUrl = "https://localhost/api/dev/stripe/checkout", IdNamespace = Guid.NewGuid().ToString("N")[..6] + "_" };
        using var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Serilog:MinimumLevel:Default", "Verbose");
            builder.UseSetting("Serilog:MinimumLevel:Override:Microsoft.AspNetCore", "Verbose");
            builder.UseSetting("Serilog:MinimumLevel:Override:Microsoft.EntityFrameworkCore.Database.Command", "Verbose");
            builder.UseSetting("Serilog:MinimumLevel:Override:Hangfire", "Verbose");
            builder.UseSetting("Identity:RateLimits:AuthIpPerMinute", "100000");
            builder.UseSetting("Identity:RateLimits:AuthAccountPerMinute", "100000");
            builder.UseSetting("Membership:BoardEmail", PrivacyHost.BoardEmail);
            builder.ConfigureServices(services =>
            {
                services.AddSingleton<ILogEventSink>(sink);
                services.RemoveOutboxDispatcher();
                services.RemoveAll<IEmailTransport>();
                services.AddSingleton<IEmailTransport>(mail);
                services.RemoveAll<IStripeGateway>();
                services.AddSingleton<IStripeGateway>(fake);
            });
        });
        var tag = new string([.. Guid.NewGuid().ToString("N")[..8].Select(c => (char)(c is >= (char)48 and <= (char)57 ? c + 49 : c))]);
        var birth = Today.AddYears(-15);
        var guardianName = "Tutora Centinela " + tag;
        var guardianEmail = $"tutora.{tag}@example.test";
        var email = $"centinela.{tag}@example.test";

        using var client = new ApiClient(factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false, AllowAutoRedirect = false }));

        // Sign-up with a password, confirmation token, a failed and a good login.
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/auth/register", new { firstName = "Nombre" + tag, lastName = "Apellido" + tag, email, password = Password, altcha = await client.SolveAltchaAsync() })).StatusCode);
        var confirmation = (await mail.WaitAsync(email)).First(m => m.TextBody.Contains("token=", StringComparison.Ordinal));
        var confirmToken = CapturingEmailTransport.TokenFrom(confirmation);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/auth/confirm-email", new { token = confirmToken })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.LoginAsync(email, "contrasena-equivocada-" + tag)).StatusCode);
        await client.SignInAsync(email, Password);

        // Profile, guardian, consents.
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/me/profile", new { nif = Nif, phone = Phone, birthDate = birth.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/me/guardian-data", new { fullName = guardianName, nif = GuardianNif, email = guardianEmail, phone = GuardianPhone })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/me/consents", new { consents = new[] { new { type = "data_processing", granted = true, textVersion = "v1" } } })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me/profile")).StatusCode);

        // A rejected profile write and an invalid body (validation and binding paths log too).
        await client.PutAsync("/api/me/profile", new { nif = "NIF-INVALIDO-" + tag, phone = "x" });

        var accountId = await ResolveAccountIdAsync(client);

        // Export (JSON and PDF), deletion request, password change.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me/export")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/me/export?format=pdf")).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/me/deletion-request", new { reason = "Motivo-Centinela-" + tag })).StatusCode);
        Assert.True((await client.PutAsync("/api/me/password", new { currentPassword = Password, newPassword = NewPassword })).IsSuccessStatusCode);

        // Password recovery: reset token travels by mail only.
        using (var anonymous = new ApiClient(factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false, AllowAutoRedirect = false })))
        {
            await anonymous.PostAsync("/api/auth/forgot-password", new { email, altcha = await anonymous.SolveAltchaAsync() });
        }

        // A payment with payer data, then board flows: reveal, sensitive export, erasure.
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<Ams.Membership.Infrastructure.MembershipDbContext>();
            db.Payments.Add(new Ams.Membership.Infrastructure.Payment
            {
                Id = Guid.CreateVersion7(),
                AccountId = accountId,
                Kind = "membership",
                Source = "stripe",
                StripeInvoiceId = "in_log_" + tag,
                StripeChargeId = "ch_log_" + tag,
                AmountGross = 20m,
                AmountNet = 19m,
                StripeFee = 1m,
                PayerName = "Pagador Centinela " + tag,
                PayerNif = "87654321X",
                PaidAt = DateTimeOffset.UtcNow.AddYears(-1),
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        using var board = new ApiClient(factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost"), HandleCookies = false, AllowAutoRedirect = false }));
        await AdminTestAuth.SignInAsync(board);
        Assert.Equal(HttpStatusCode.OK, (await board.PostAsync($"/api/admin/members/{accountId}/reveal", new { fields = new[] { "nif", "phone", "guardian" }, reason = "Comprobación de datos" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await board.PostAsync("/api/admin/members/export", new { format = "csv", columns = new[] { "lastName", "nif", "phone", "guardianName", "guardianNif", "guardianEmail", "guardianPhone" }, includeSensitive = true, reason = "Declaración anual", q = "Apellido" + tag })).StatusCode);
        var username = (await ApiClient.JsonAsync(await board.GetAsync($"/api/admin/people/{accountId}"))).GetProperty("username").GetString();
        Assert.Equal(HttpStatusCode.OK, (await board.PostAsync($"/api/admin/privacy/accounts/{accountId}/erase", new { confirm = username, reason = "Solicitud de la persona" })).StatusCode);

        var events = sink.Events;
        Assert.True(events.Count > 50, $"only {events.Count} log events captured: the sink is probably not wired");
        // Positive controls: application and EF Core command logs really went through the sink.
        Assert.Contains(events, e => e.Contains("Account erased (source", StringComparison.Ordinal));
        Assert.Contains(events, e => e.Contains("Executed DbCommand", StringComparison.Ordinal));
        var forbidden = new[]
        {
            Nif, GuardianNif, Phone, GuardianPhone, "600123456", Password, NewPassword, confirmToken,
            birth.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), birth.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
            guardianName, guardianEmail, "87654321X", "Pagador Centinela", "Motivo-Centinela", "NIF-INVALIDO-",
            "contrasena-equivocada-", email, "Nombre" + tag, "Apellido" + tag,
        };
        foreach (var value in forbidden)
        {
            var leaks = events.Where(e => e.Contains(value, StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
            Assert.True(leaks.Count == 0, $"'{value}' appears in the logs, e.g.: {string.Join(" | ", leaks.Select(l => l.Length > 300 ? l[..300] : l))}");
        }
    }

    private static async Task<Guid> ResolveAccountIdAsync(ApiClient client)
    {
        var me = await ApiClient.JsonAsync(await client.GetAsync("/api/me"));
        return me.GetProperty("id").GetGuid();
    }
}
