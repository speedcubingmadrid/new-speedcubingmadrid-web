using System.Globalization;
using System.Net;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Api.IntegrationTests.Membership;
using Ams.Identity.Contracts;
using Ams.Identity.Infrastructure;
using Ams.Membership.Infrastructure;
using Ams.Messaging.Contracts;
using Ams.SharedKernel.Security;
using Ams.Stripe;
using Ams.Stripe.Testing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ams.Api.IntegrationTests.Privacy;

/// <summary>
/// Host for the data-protection tests (M5): fake Stripe, a recording <see cref="IEmailService"/>, no outbox dispatcher, the test
/// admin sign-in, a board e-mail, and optional configuration overrides (the retention flags). Hosts share the fixture database.
/// </summary>
internal sealed class PrivacyHost : IDisposable
{
    public const string BoardEmail = "junta-privacidad@example.test";

    private static readonly Lock Gate = new();
    private static readonly Dictionary<string, PrivacyHost> Hosts = [];

    private readonly WebApplicationFactory<Program> _factory;

    private PrivacyHost(ApiFixture fixture, IReadOnlyDictionary<string, string> settings)
    {
        Fake = new FakeStripeGateway
        {
            CheckoutBaseUrl = "https://localhost/api/dev/stripe/checkout",
            IdNamespace = Guid.NewGuid().ToString("N")[..6] + "_",
        };
        _factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Membership:BoardEmail", BoardEmail);
            builder.UseSetting("Identity:RateLimits:AuthIpPerMinute", "100000");
            builder.UseSetting("Identity:RateLimits:AuthAccountPerMinute", "100000");
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureServices(services =>
            {
                services.RemoveOutboxDispatcher();
                services.RemoveAll<IEmailTransport>();
                services.AddSingleton<IEmailTransport>(new CapturingEmailTransport());
                services.RemoveAll<IEmailService>();
                services.AddSingleton<IEmailService>(Mails);
                services.RemoveAll<IStripeGateway>();
                services.AddSingleton<IStripeGateway>(Fake);
                services.AddTransient<IStartupFilter, PrivacyAdminLoginFilter>();
            });
        });
    }

    /// <summary>
    /// Default configuration with the ex-member rule actually applying (production default is dry run, D-055, so tests switch it
    /// off explicitly); inactive-account and e-mail-log retention off.
    /// </summary>
    public static PrivacyHost Default(ApiFixture fixture) => Get(
        fixture,
        "default",
        new Dictionary<string, string>
        {
            ["Privacy:Retention:ExMembers:DryRun"] = "false",
            ["Privacy:Retention:InactiveAccounts:Enabled"] = "false",
            ["Privacy:Retention:EmailLog:Enabled"] = "false",
        });

    /// <summary>All retention rules on (the to-confirm ones too).</summary>
    public static PrivacyHost AllRetention(ApiFixture fixture) => Get(
        fixture,
        "all",
        new Dictionary<string, string>
        {
            ["Privacy:Retention:ExMembers:DryRun"] = "false",
            ["Privacy:Retention:InactiveAccounts:Enabled"] = "true",
            ["Privacy:Retention:InactiveAccounts:DryRun"] = "false",
            ["Privacy:Retention:EmailLog:Enabled"] = "true",
        });

    /// <summary>Ex-member rule in dry-run mode.</summary>
    public static PrivacyHost DryRun(ApiFixture fixture) => Get(
        fixture,
        "dry",
        new Dictionary<string, string>
        {
            ["Privacy:Retention:ExMembers:DryRun"] = "true",
            ["Privacy:Retention:InactiveAccounts:Enabled"] = "true",
            ["Privacy:Retention:InactiveAccounts:DryRun"] = "true",
        });

    private static PrivacyHost Get(ApiFixture fixture, string name, IReadOnlyDictionary<string, string> settings)
    {
        lock (Gate)
        {
            if (!Hosts.TryGetValue(name, out var host))
            {
                Hosts[name] = host = new PrivacyHost(fixture, settings);
            }

            return host;
        }
    }

    public FakeStripeGateway Fake { get; }

    public RecordingEmailService Mails { get; } = new();

    public IServiceProvider Services => _factory.Services;

    public void Dispose() => _factory.Dispose();

    public ApiClient NewClient() => new(_factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = false,
        AllowAutoRedirect = false,
    }));

    /// <summary>A client signed in with the admin cookie (real policies) and its CSRF token.</summary>
    public async Task<ApiClient> AdminAsync(string roles = AdminAuth.RoleBoard, string email = "junta@example.test", Guid? accountId = null, int authMinutesAgo = 0)
    {
        var client = NewClient();
        var response = await client.GetAsync($"/__test/admin-login?email={Uri.EscapeDataString(email)}&roles={roles}&accountId={accountId}&authMinutesAgo={authMinutesAgo}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var csrf = await client.GetAsync("/api/admin/csrf");
        if (csrf.IsSuccessStatusCode)
        {
            client.SetCsrfToken((await ApiClient.JsonAsync(csrf)).GetProperty("token").GetString()!);
        }

        return client;
    }

    /// <summary>Registers a fresh account through the public API and returns a signed-in client.</summary>
    public async Task<(ApiClient Client, Guid AccountId, string Email)> SignedInUserAsync(string firstName = "Ana", string lastName = "García")
    {
        var email = AuthHost.NewEmail();
        using (var anonymous = NewClient())
        {
            var response = await anonymous.PostAsync("/api/auth/register", new { firstName, lastName, email, password = AuthHost.Password, altcha = await anonymous.SolveAltchaAsync() });
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        }

        var client = NewClient();
        await client.SignInAsync(email);
        var me = await ApiClient.JsonAsync(await client.GetAsync("/api/me"));
        return (client, me.GetProperty("id").GetGuid(), email);
    }

    // ---- data helpers ----

    public async Task<T> WithMembership<T>(Func<MembershipDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<MembershipDbContext>());
    }

    public async Task<T> WithIdentity<T>(Func<IdentityDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IdentityDbContext>());
    }

    public async Task<T> WithScoped<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    public async Task<(Guid Id, string Email)> NewAccountAsync(string lastName = "Privacidad", string firstName = "Ana", DateOnly? birth = null)
    {
        return await WithScoped(async sp =>
        {
            var identity = sp.GetRequiredService<IIdentityApi>();
            var email = AuthHost.NewEmail();
            var result = await identity.RegisterAsync(new RegisterAccountRequest(firstName, lastName, email, AuthHost.Password), signIn: false);
            Assert.Equal(RegisterOutcome.Created, result.Outcome);
            if (birth is { } date)
            {
                Assert.Equal(SetBirthDateOutcome.Set, await identity.SetBirthDateAsync(result.AccountId!.Value, date));
            }

            return (result.AccountId!.Value, email);
        });
    }

    public Task AddPeriodAsync(Guid account, DateTimeOffset start, DateTimeOffset end, bool closed = true) =>
        WithMembership(async db =>
        {
            db.Periods.Add(new MembershipPeriod
            {
                Id = Guid.CreateVersion7(),
                AccountId = account,
                StartsAt = start,
                EndsAt = end,
                Cause = BillingValues.CauseJoin,
                CreatedAt = start,
                ClosedAt = closed ? end : null,
                EndCause = closed ? BillingValues.EndExpired : null,
                EndReason = closed ? "motivo escrito por la junta" : null,
            });
            await db.SaveChangesAsync();
            return 0;
        });

    public Task AddPaymentAsync(Guid account, DateTimeOffset paidAt, string payerName = "Pagador Prueba", string? payerNif = "12345678Z", Guid? paidBy = null) =>
        WithMembership(async db =>
        {
            db.Payments.Add(new Payment
            {
                Id = Guid.CreateVersion7(),
                AccountId = account,
                PaidByAccountId = paidBy,
                Kind = BillingValues.KindMembership,
                Source = BillingValues.SourceStripe,
                StripeInvoiceId = "in_priv_" + Guid.NewGuid().ToString("N")[..12],
                StripeChargeId = "ch_priv_" + Guid.NewGuid().ToString("N")[..12],
                ReceiptNumber = "R-" + Guid.NewGuid().ToString("N")[..6],
                ReceiptUrl = "https://pay.stripe.test/receipts/" + Guid.NewGuid().ToString("N")[..8],
                AmountGross = 20m,
                StripeFee = 0.55m,
                AmountNet = 19.45m,
                PayerName = payerName,
                PayerNif = payerNif,
                PaidAt = paidAt,
                CreatedAt = paidAt,
                UpdatedAt = paidAt,
            });
            await db.SaveChangesAsync();
            return 0;
        });

    public Task SetMemberAsync(Guid account, Action<Member> set) =>
        WithMembership(async db =>
        {
            var now = DateTimeOffset.UtcNow;
            var member = await db.Members.FirstOrDefaultAsync(m => m.AccountId == account);
            if (member is null)
            {
                member = new Member { AccountId = account, CreatedAt = now, UpdatedAt = now };
                db.Members.Add(member);
            }

            set(member);
            await db.SaveChangesAsync();
            return 0;
        });

    /// <summary>Moves an account into the past: creation date and the last activity of every session.</summary>
    public Task AgeAccountAsync(Guid account, TimeSpan age) =>
        WithIdentity(async db =>
        {
            var when = DateTimeOffset.UtcNow - age;
            await db.Accounts.Where(a => a.Id == account).ExecuteUpdateAsync(s => s.SetProperty(a => a.CreatedAt, when));
            await db.Sessions.Where(x => x.AccountId == account).ExecuteUpdateAsync(s => s.SetProperty(x => x.LastSeenAt, when));
            return 0;
        });

    public async Task<List<string>> AuditActionsAsync(string entityId)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        return await db.Database
            .SqlQuery<string>($"SELECT action AS \"Value\" FROM audit.audit_log WHERE entity_id = {entityId} ORDER BY id")
            .ToListAsync();
    }

    public async Task<string?> LastAuditDataAsync(string action, string entityId)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        return await db.Database
            .SqlQuery<string>($"SELECT data::text AS \"Value\" FROM audit.audit_log WHERE action = {action} AND entity_id = {entityId} ORDER BY id DESC LIMIT 1")
            .FirstOrDefaultAsync();
    }

    /// <summary>Inserts an <c>email_log</c> row as the mail queue would have left it.</summary>
    public async Task<Guid> AddMailLogAsync(Guid? account, string status, DateTimeOffset createdAt, string recipient = "destino@example.test", string subject = "Asunto con datos")
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<Ams.Messaging.Infrastructure.MessagingDbContext>();
        var row = new Ams.Messaging.Domain.EmailLog
        {
            Id = Guid.CreateVersion7(),
            Template = "membership/welcome",
            Category = "membership",
            AccountId = account,
            Recipients = $"[\"{recipient}\"]",
            Subject = subject,
            ReplyTo = "responder@example.test",
            ModelJson = "{\"first_name\":\"Ana\"}",
            Status = status,
            CreatedAt = createdAt,
            SentAt = status == "sent" ? createdAt : null,
        };
        db.EmailLog.Add(row);
        await db.SaveChangesAsync();
        return row.Id;
    }

    public async Task<Ams.Messaging.Domain.EmailLog> MailLogAsync(Guid id)
    {
        await using var scope = Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<Ams.Messaging.Infrastructure.MessagingDbContext>().EmailLog.AsNoTracking().SingleAsync(e => e.Id == id);
    }

    public static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>
/// Test-only admin sign-in like <c>TestAdminLoginFilter</c>, plus <c>authMinutesAgo</c>: how old the authentication is, to exercise
/// the <c>recent_auth</c> policy (stale = <c>403 reauth_required</c>).
/// </summary>
internal sealed class PrivacyAdminLoginFilter : IStartupFilter
{
    public Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> Configure(Action<Microsoft.AspNetCore.Builder.IApplicationBuilder> next) => app =>
    {
        app.Use(async (http, continuation) =>
        {
            if (http.Request.Path != "/__test/admin-login")
            {
                await continuation();
                return;
            }

            var query = http.Request.Query;
            var claims = new List<System.Security.Claims.Claim>
            {
                new(AdminAuth.ClaimEmail, query["email"].ToString()),
                new(AdminAuth.ClaimName, "Admin de prueba"),
            };
            claims.AddRange(query["roles"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(r => new System.Security.Claims.Claim(System.Security.Claims.ClaimTypes.Role, r)));
            if (query["accountId"].ToString() is { Length: > 0 } account)
            {
                claims.Add(new System.Security.Claims.Claim(AdminAuth.ClaimAccountId, account));
            }

            _ = int.TryParse(query["authMinutesAgo"], out var minutesAgo);
            var principal = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(claims, AdminAuth.Scheme, AdminAuth.ClaimName, System.Security.Claims.ClaimTypes.Role));
            await Microsoft.AspNetCore.Authentication.AuthenticationHttpContextExtensions.SignInAsync(http, AdminAuth.Scheme, principal, new Microsoft.AspNetCore.Authentication.AuthenticationProperties
            {
                Items =
                {
                    ["abs_exp"] = DateTimeOffset.UtcNow.AddHours(8).ToString("O", CultureInfo.InvariantCulture),
                    ["auth_time"] = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo).ToString("O", CultureInfo.InvariantCulture),
                },
            });
            http.Response.StatusCode = StatusCodes.Status204NoContent;
        });
        next(app);
    };
}
