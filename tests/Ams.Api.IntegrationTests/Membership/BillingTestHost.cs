using System.Net;
using System.Text;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Identity.Contracts;
using Ams.Membership.Infrastructure;
using Ams.Messaging.Contracts;
using Ams.Stripe;
using Ams.Stripe.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ams.Api.IntegrationTests.Membership;

/// <summary>
/// A host derived from the shared fixture with ONE <see cref="FakeStripeGateway"/> shared by the whole host (like the dev
/// simulator), used by the webhook, expiry and simulator tests. Accounts are created through <see cref="IIdentityApi"/>.
/// </summary>
internal sealed class BillingHost : IDisposable
{
    private static readonly Lock Gate = new();
    private static BillingHost? _plain;
    private static BillingHost? _simulator;

    private readonly WebApplicationFactory<Program> _factory;

    private BillingHost(ApiFixture fixture, bool simulator)
    {
        Fake = new FakeStripeGateway
        {
            CheckoutBaseUrl = "https://localhost/api/dev/stripe/checkout",
            PortalBaseUrl = "https://localhost/api/dev/stripe/portal",
            IdNamespace = Guid.NewGuid().ToString("N")[..6] + "_", // hosts share one database: ids must not collide
        };
        _factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Stripe:Simulator", simulator ? "true" : "false");
            builder.UseSetting("Membership:BoardEmail", BoardEmail);
            builder.ConfigureServices(services =>
            {
                services.RemoveOutboxDispatcher();
                services.RemoveAll<IEmailTransport>();
                services.AddSingleton<IEmailTransport>(new CapturingEmailTransport());
                services.RemoveAll<IEmailService>();
                services.AddSingleton<IEmailService>(Mails);
                services.RemoveAll<IStripeGateway>();
                services.AddSingleton<IStripeGateway>(Fake);
            });
        });
    }

    /// <summary>Host with the simulator OFF (the normal state: <c>/api/dev/stripe</c> answers 404).</summary>
    public static BillingHost Plain(ApiFixture fixture)
    {
        lock (Gate)
        {
            return _plain ??= new BillingHost(fixture, simulator: false);
        }
    }

    /// <summary>Host with <c>Stripe:Simulator=true</c>.</summary>
    public static BillingHost WithSimulator(ApiFixture fixture)
    {
        lock (Gate)
        {
            return _simulator ??= new BillingHost(fixture, simulator: true);
        }
    }

    public const string BoardEmail = "junta@example.test";

    public FakeStripeGateway Fake { get; }

    /// <summary>Every membership e-mail queued through <see cref="IEmailService"/> on this host (nothing is sent).</summary>
    public RecordingEmailService Mails { get; } = new();

    public IServiceProvider Services => _factory.Services;

    public HttpClient NewHttpClient() => _factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = false,
        AllowAutoRedirect = false,
    });

    public void Dispose() => _factory.Dispose();

    public async Task<Guid> NewAccountAsync()
    {
        await using var scope = Services.CreateAsyncScope();
        var identity = scope.ServiceProvider.GetRequiredService<IIdentityApi>();
        var result = await identity.RegisterAsync(
            new RegisterAccountRequest("Ana", "García", AuthHost.NewEmail(), AuthHost.Password), signIn: false);
        Assert.Equal(RegisterOutcome.Created, result.Outcome);
        return result.AccountId!.Value;
    }

    public async Task<T> WithDb<T>(Func<MembershipDbContext, Task<T>> action)
    {
        await using var scope = Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<MembershipDbContext>());
    }

    public static IReadOnlyDictionary<string, string> MembershipMetadata(Guid accountId, string kind = "membership") =>
        new Dictionary<string, string> { ["kind"] = kind, ["account_id"] = accountId.ToString() };

    /// <summary>Opens a Checkout session for the account on the fake (what the join API does) and stores it on the member row.</summary>
    public async Task<StripeCheckoutSession> StartCheckoutAsync(Guid accountId, string kind = "membership", bool storeOnMember = true)
    {
        var session = await Fake.CreateSubscriptionCheckoutAsync(
            new CreateCheckoutSessionRequest(
                null, "member@example.test", accountId.ToString(), MembershipMetadata(accountId, kind),
                "https://localhost/hazte-socio/gracias?session_id={CHECKOUT_SESSION_ID}", "https://localhost/hazte-socio?step=pago"),
            CancellationToken.None);
        if (storeOnMember)
        {
            await WithDb(async db =>
            {
                var now = DateTimeOffset.UtcNow;
                var member = await db.Members.FirstOrDefaultAsync(m => m.AccountId == accountId);
                if (member is null)
                {
                    member = new Member { AccountId = accountId, CreatedAt = now, UpdatedAt = now };
                    db.Members.Add(member);
                }

                member.CheckoutSessionId = session.Id;
                member.CheckoutStartedAt = now;
                await db.SaveChangesAsync();
                return 0;
            });
        }

        return session;
    }

    /// <summary>Signs <paramref name="json"/> with the fake secret and POSTs it to the webhook endpoint.</summary>
    public async Task<HttpResponseMessage> PostWebhookAsync(string json, string? signature = null)
    {
        using var client = NewHttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/stripe")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Stripe-Signature", signature ?? Fake.SignWebhook(json));
        return await client.SendAsync(request);
    }

    /// <summary>Builds and posts an event; returns the response.</summary>
    public Task<HttpResponseMessage> SendAsync(string type, string objectType, string objectId, string? eventId = null, IReadOnlyDictionary<string, string>? metadata = null) =>
        PostWebhookAsync(Fake.BuildEvent(eventId ?? "evt_it_" + Guid.NewGuid().ToString("N"), type, objectType, objectId, metadata));

    public static async Task<string> StatusOfAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiClient.JsonAsync(response)).GetProperty("status").GetString()!;
    }

    public async Task<int> OutboxCountAsync(Guid accountId, string eventTypeName) =>
        await WithDb(db => db.Database
            .SqlQuery<int>($"SELECT count(*)::int AS \"Value\" FROM membership.outbox_messages WHERE type LIKE {"%" + eventTypeName + ",%"} AND payload ->> 'AccountId' = {accountId.ToString()}")
            .SingleAsync());
}

/// <summary>Recording <see cref="IEmailService"/>: keeps what was queued and honours the deduplication key like the real queue.</summary>
internal sealed class RecordingEmailService : IEmailService
{
    private readonly Lock _gate = new();
    private readonly List<TemplatedEmail> _sent = [];
    private readonly HashSet<string> _keys = [];

    public IReadOnlyList<TemplatedEmail> All
    {
        get
        {
            lock (_gate)
            {
                return [.. _sent];
            }
        }
    }

    /// <summary>The membership mails of an account (the identity mails, e.g. the sign-up confirmation, are not of interest here).</summary>
    public IReadOnlyList<TemplatedEmail> For(Guid accountId) =>
        [.. All.Where(m => m.AccountId == accountId && m.Template.StartsWith("membership/", StringComparison.Ordinal))];

    public Task<bool> EnqueueAsync(TemplatedEmail email, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (email.DeduplicationKey is { } key && !_keys.Add(key))
            {
                return Task.FromResult(false);
            }

            _sent.Add(email);
            return Task.FromResult(true);
        }
    }
}
