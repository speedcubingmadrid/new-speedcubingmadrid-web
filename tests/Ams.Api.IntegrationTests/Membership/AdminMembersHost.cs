using Ams.Google;
using Ams.Google.Testing;
using System.Globalization;
using System.Net;
using System.Security.Claims;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Identity.Contracts;
using Ams.Identity.Infrastructure;
using Ams.Membership.Infrastructure;
using Ams.Messaging.Contracts;
using Ams.SharedKernel.Security;
using Ams.Stripe;
using Ams.Stripe.Testing;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ams.Api.IntegrationTests.Membership;

/// <summary>
/// Test-only sign-in for the <c>admin</c> cookie scheme: <c>GET /__test/admin-login?email=&amp;roles=board,content_editor&amp;accountId=</c>
/// issues the real admin cookie (same scheme, policies and cookie handler as production), so the permission matrix is real.
/// </summary>
internal sealed class TestAdminLoginFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (http, continuation) =>
        {
            if (http.Request.Path != "/__test/admin-login")
            {
                await continuation();
                return;
            }

            var query = http.Request.Query;
            var claims = new List<Claim>
            {
                new(AdminAuth.ClaimEmail, query["email"].ToString()),
                new(AdminAuth.ClaimName, "Admin de prueba"),
            };
            claims.AddRange(query["roles"].ToString().Split(',', StringSplitOptions.RemoveEmptyEntries).Select(r => new Claim(ClaimTypes.Role, r)));
            if (query["accountId"].ToString() is { Length: > 0 } account)
            {
                claims.Add(new Claim(AdminAuth.ClaimAccountId, account));
            }

            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, AdminAuth.Scheme, AdminAuth.ClaimName, ClaimTypes.Role));
            await http.SignInAsync(AdminAuth.Scheme, principal, new AuthenticationProperties
            {
                Items =
                {
                    ["abs_exp"] = DateTimeOffset.UtcNow.AddHours(8).ToString("O", CultureInfo.InvariantCulture),
                    ["auth_time"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                },
            });
            http.Response.StatusCode = StatusCodes.Status204NoContent;
        });
        next(app);
    };
}

/// <summary>Host for the M4 member-admin tests: fake Stripe, recording mails, no outbox dispatcher, test admin sign-in.</summary>
internal sealed class AdminMembersHost : IDisposable
{
    private static readonly Lock Gate = new();
    private static AdminMembersHost? _shared;
    private static AdminMembersHost? _galleries;

    private readonly WebApplicationFactory<Program> _factory;

    private AdminMembersHost(ApiFixture fixture, bool galleries = false)
    {
        GalleriesPath = Path.Combine(Path.GetTempPath(), "ams-it-galleries-" + Guid.NewGuid().ToString("N"));
        Fake = new FakeStripeGateway
        {
            CheckoutBaseUrl = "https://localhost/api/dev/stripe/checkout",
            IdNamespace = Guid.NewGuid().ToString("N")[..6] + "_",
        };
        DocumentsPath = Path.Combine(Path.GetTempPath(), "ams-it-docs-" + Guid.NewGuid().ToString("N"));
        _factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("MemberDocuments:Path", DocumentsPath);
            builder.UseSetting("Identity:RateLimits:AuthIpPerMinute", "100000");
            builder.UseSetting("Identity:RateLimits:AuthAccountPerMinute", "100000");
            builder.UseSetting("Galleries:Path", GalleriesPath);
            if (galleries)
            {
                builder.UseSetting("Google:GalleriesFolderId", GalleriesFolderId);
                builder.UseSetting("Google:ServiceAccountKeyPath", "/keys/not-used-by-the-fake.json");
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
                services.AddTransient<IStartupFilter, TestAdminLoginFilter>();
                services.RemoveAll<IGoogleDrive>();
                services.AddSingleton<IGoogleDrive>(Drive);
            });
        });
    }

    public static AdminMembersHost Shared(ApiFixture fixture)
    {
        lock (Gate)
        {
            return _shared ??= new AdminMembersHost(fixture);
        }
    }

    /// <summary>A host whose Drive has a "Galerías" folder (<see cref="GalleriesFolderId"/>) in <see cref="Drive"/>.</summary>
    public static AdminMembersHost WithGalleries(ApiFixture fixture)
    {
        lock (Gate)
        {
            return _galleries ??= new AdminMembersHost(fixture, galleries: true);
        }
    }

    public const string GalleriesFolderId = "galleries-root";

    public string GalleriesPath { get; }

    public FakeGoogleDrive Drive { get; } = new();

    public string DocumentsPath { get; }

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

    /// <summary>A client signed in with the admin cookie and (when the API issues one) the CSRF token.</summary>
    public async Task<ApiClient> AdminAsync(string roles = AdminAuth.RoleBoard, string email = "junta@example.test", Guid? accountId = null)
    {
        var client = NewClient();
        var response = await client.GetAsync($"/__test/admin-login?email={Uri.EscapeDataString(email)}&roles={roles}&accountId={accountId}");
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var csrf = await client.GetAsync("/api/admin/csrf");
        if (csrf.IsSuccessStatusCode)
        {
            client.SetCsrfToken((await ApiClient.JsonAsync(csrf)).GetProperty("token").GetString()!);
        }

        return client;
    }

    /// <summary>Registers a fresh account through the public API and returns a signed-in (member cookie) client.</summary>
    public async Task<(ApiClient Client, Guid AccountId, string Email)> SignedInUserAsync()
    {
        var email = AuthHost.NewEmail();
        using (var anonymous = NewClient())
        {
            var response = await anonymous.PostAsync("/api/auth/register", new { firstName = "Ana", lastName = "García", email, password = AuthHost.Password, altcha = await anonymous.SolveAltchaAsync() });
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

    /// <summary>A real account (credentials included) through <see cref="IIdentityApi"/>.</summary>
    public async Task<(Guid Id, string Email)> NewAccountAsync(string lastName, DateOnly? birth = null, string firstName = "Ana", bool withNif = true)
    {
        await using var scope = Services.CreateAsyncScope();
        var identity = scope.ServiceProvider.GetRequiredService<IIdentityApi>();
        var email = AuthHost.NewEmail();
        var result = await identity.RegisterAsync(new RegisterAccountRequest(firstName, lastName, email, AuthHost.Password), signIn: false);
        Assert.Equal(RegisterOutcome.Created, result.Outcome);
        if (birth is { } date)
        {
            Assert.Equal(SetBirthDateOutcome.Set, await identity.SetBirthDateAsync(result.AccountId!.Value, date));
            if (withNif && date <= DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-18))
            {
                // Adults always have a NIF (board decision 2026-12-12).
                Assert.True((await scope.ServiceProvider.GetRequiredService<Ams.Membership.Contracts.IMembershipApi>().SetNifAsync(result.AccountId!.Value, "12345678Z")).Succeeded);
            }
        }

        return (result.AccountId!.Value, email);
    }

    public Task AddPeriodAsync(Guid account, DateTimeOffset start, DateTimeOffset end, string cause = BillingValues.CauseJoin, bool closed = false) =>
        WithMembership(async db =>
        {
            db.Periods.Add(new MembershipPeriod
            {
                Id = Guid.CreateVersion7(),
                AccountId = account,
                StartsAt = start,
                EndsAt = end,
                Cause = cause,
                CreatedAt = start,
                ClosedAt = closed ? end : null,
                EndCause = closed ? BillingValues.EndExpired : null,
            });
            await db.SaveChangesAsync();
            return 0;
        });

    public Task GrantPublishDataAsync(Guid account, bool granted = true) =>
        WithMembership(async db =>
        {
            db.Consents.Add(new Consent
            {
                Id = Guid.CreateVersion7(),
                AccountId = account,
                Type = "publish_data",
                Granted = granted,
                TextVersion = "v1",
                GivenByAccountId = account,
                GivenAt = DateTimeOffset.UtcNow,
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

    public async Task<int> OutboxCountAsync(Guid accountId, string eventTypeName) =>
        await WithMembership(db => db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM membership.outbox_messages WHERE type LIKE {"%" + eventTypeName + ",%"} AND payload ->> 'AccountId' = {accountId.ToString()}")
            .SingleAsync());

    public async Task<List<(string Action, string Actor, string Data)>> AuditAsync(string entityId)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        return (await db.Database
                .SqlQuery<string>($"SELECT action || '|' || coalesce(actor_email, '') || '|' || coalesce(data::text, '') AS \"Value\" FROM audit.audit_log WHERE entity_id = {entityId} ORDER BY id")
                .ToListAsync())
            .Select(s => s.Split('|', 3)).Select(p => (p[0], p[1], p[2]))
            .ToList();
    }

    public async Task<string?> LastAuditDataAsync(string action)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        return await db.Database
            .SqlQuery<string>($"SELECT data::text AS \"Value\" FROM audit.audit_log WHERE action = {action} ORDER BY id DESC LIMIT 1")
            .FirstOrDefaultAsync();
    }

    /// <summary>Inserts bare identity accounts (no credentials) in bulk, for the volume test.</summary>
    public async Task InsertAccountsAsync(IReadOnlyList<Account> accounts)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        db.Accounts.AddRange(accounts);
        await db.SaveChangesAsync();
    }

    public async Task DeleteAccountsAsync(IReadOnlyList<Guid> ids)
    {
        await using var scope = Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Accounts.Where(a => ids.Contains(a.Id)).ExecuteDeleteAsync();
        var members = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        await members.Periods.Where(p => ids.Contains(p.AccountId)).ExecuteDeleteAsync();
        await members.Members.Where(p => ids.Contains(p.AccountId)).ExecuteDeleteAsync();
        await members.Subscriptions.Where(p => ids.Contains(p.AccountId)).ExecuteDeleteAsync();
    }
}
