using System.Globalization;
using System.Net;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Membership.Infrastructure;
using Ams.Messaging.Contracts;
using Ams.Stripe;
using Ams.Stripe.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ams.Api.IntegrationTests.Membership;

/// <summary>
/// <see cref="IStripeGateway"/> that delegates to a <see cref="FakeStripeGateway"/> and remembers the customers it was asked to
/// create (the fake keeps them private).
/// </summary>
internal sealed class RecordingStripeGateway(FakeStripeGateway inner) : IStripeGateway
{
    private readonly List<(string Id, CreateCustomerRequest Request)> _customers = [];

    public FakeStripeGateway Fake => inner;

    public IReadOnlyList<(string Id, CreateCustomerRequest Request)> Customers
    {
        get
        {
            lock (_customers)
            {
                return [.. _customers];
            }
        }
    }

    public async Task<string> CreateCustomerAsync(CreateCustomerRequest request, CancellationToken cancellationToken)
    {
        var id = await inner.CreateCustomerAsync(request, cancellationToken);
        lock (_customers)
        {
            _customers.Add((id, request));
        }

        return id;
    }

    public Task<StripeCheckoutSession> CreateSubscriptionCheckoutAsync(CreateCheckoutSessionRequest request, CancellationToken cancellationToken) =>
        inner.CreateSubscriptionCheckoutAsync(request, cancellationToken);

    public Task<StripeCustomer?> GetCustomerAsync(string customerId, CancellationToken cancellationToken) =>
        inner.GetCustomerAsync(customerId, cancellationToken);

    public Task<StripeCheckoutSession?> GetCheckoutSessionAsync(string sessionId, CancellationToken cancellationToken) =>
        inner.GetCheckoutSessionAsync(sessionId, cancellationToken);

    public Task<StripeSubscription?> GetSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken) =>
        inner.GetSubscriptionAsync(subscriptionId, cancellationToken);

    public Task<StripeInvoice?> GetInvoiceAsync(string invoiceId, CancellationToken cancellationToken) =>
        inner.GetInvoiceAsync(invoiceId, cancellationToken);

    public Task<StripeCharge?> GetChargeAsync(string chargeId, CancellationToken cancellationToken) =>
        inner.GetChargeAsync(chargeId, cancellationToken);

    public Task<StripeBalanceTransaction?> GetBalanceTransactionAsync(string balanceTransactionId, CancellationToken cancellationToken) =>
        inner.GetBalanceTransactionAsync(balanceTransactionId, cancellationToken);

    public Task<StripeBillingPortalSession> CreatePortalSessionAsync(string customerId, CancellationToken cancellationToken) =>
        inner.CreatePortalSessionAsync(customerId, cancellationToken);

    public Task<StripeSubscription> CancelSubscriptionAsync(string subscriptionId, SubscriptionCancellation mode, CancellationToken cancellationToken) =>
        inner.CancelSubscriptionAsync(subscriptionId, mode, cancellationToken);

    public Task<StripeSubscription> ResumeSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken) =>
        inner.ResumeSubscriptionAsync(subscriptionId, cancellationToken);

    public StripeWebhookEvent ConstructWebhookEvent(string payload, string? signatureHeader) =>
        inner.ConstructWebhookEvent(payload, signatureHeader);
}

/// <summary>A host derived from the shared fixture with a recording fake Stripe gateway and relaxed join rate limits.</summary>
internal sealed class JoinHost : IDisposable
{
    private static readonly Lock Gate = new();
    private static JoinHost? _shared;

    private readonly WebApplicationFactory<Program> _factory;

    private JoinHost(ApiFixture fixture, int joinPerHour)
    {
        Stripe = new RecordingStripeGateway(new FakeStripeGateway
        {
            IdNamespace = Guid.NewGuid().ToString("N")[..6] + "_", // hosts share one database: ids must not collide
        });
        _factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Identity:RateLimits:AuthIpPerMinute", "100000");
            builder.UseSetting("Identity:RateLimits:AuthAccountPerMinute", "100000");
            builder.UseSetting("Membership:Join:RateLimitPerHour", joinPerHour.ToString(CultureInfo.InvariantCulture));
            builder.ConfigureServices(services =>
            {
                services.RemoveOutboxDispatcher();
                services.RemoveAll<IEmailTransport>();
                services.AddSingleton<IEmailTransport>(new CapturingEmailTransport());
                services.RemoveAll<IStripeGateway>();
                services.AddSingleton<IStripeGateway>(Stripe);
            });
        });
    }

    public static JoinHost Shared(ApiFixture fixture)
    {
        lock (Gate)
        {
            return _shared ??= new JoinHost(fixture, 100_000);
        }
    }

    /// <summary>A separate host with a strict join limit (disposed by the caller).</summary>
    public static JoinHost WithLimit(ApiFixture fixture, int perHour) => new(fixture, perHour);

    public void Dispose() => _factory.Dispose();

    public RecordingStripeGateway Stripe { get; }

    public FakeStripeGateway Fake => Stripe.Fake;

    public IServiceProvider Services => _factory.Services;

    public ApiClient NewClient() => new(_factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = false,
        AllowAutoRedirect = false,
    }));

    /// <summary>Registers (through the auth API) a fresh account and returns a signed-in client plus its id and e-mail.</summary>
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
        return (client, await AccountIdAsync(client), email);
    }

    public static async Task<Guid> AccountIdAsync(ApiClient client)
    {
        var me = await ApiClient.JsonAsync(await client.GetAsync("/api/me"));
        return me.GetProperty("id").GetGuid();
    }

    /// <summary>Makes the account a member for a year (no webhook code involved).</summary>
    public async Task AddPeriodAsync(Guid accountId, DateTimeOffset start, DateTimeOffset? end = null)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        db.Periods.Add(new MembershipPeriod
        {
            Id = Guid.CreateVersion7(),
            AccountId = accountId,
            StartsAt = start,
            EndsAt = end ?? start.AddYears(1),
            Cause = BillingValues.CauseJoin,
            CreatedAt = start,
        });
        await db.SaveChangesAsync();
    }

    public async Task AddSubscriptionAsync(Guid accountId, string status, bool cancelAtPeriodEnd)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        var now = DateTimeOffset.UtcNow;
        db.Subscriptions.Add(new Subscription
        {
            Id = Guid.CreateVersion7(),
            AccountId = accountId,
            StripeCustomerId = "cus_x",
            StripeSubscriptionId = "sub_" + Guid.NewGuid().ToString("N")[..10],
            Status = status,
            CancelAtPeriodEnd = cancelAtPeriodEnd,
            CurrentPeriodEnd = now.AddYears(1),
            CreatedAt = now,
            UpdatedAt = now,
        });
        await db.SaveChangesAsync();
    }

    public async Task AddPaymentAsync(Guid accountId, DateTimeOffset paidAt, string status = BillingValues.PaymentPaid, decimal refunded = 0m)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        db.Payments.Add(new Payment
        {
            Id = Guid.CreateVersion7(),
            AccountId = accountId,
            StripeInvoiceId = "in_" + Guid.NewGuid().ToString("N")[..10],
            StripeChargeId = "ch_" + Guid.NewGuid().ToString("N")[..10],
            AmountGross = 10m,
            StripeFee = 0.25m,
            AmountNet = 9.75m,
            RefundedAmount = refunded,
            ReceiptUrl = "https://pay.stripe.test/receipts/x",
            Status = status,
            PaidAt = paidAt,
            CreatedAt = paidAt,
            UpdatedAt = paidAt,
        });
        await db.SaveChangesAsync();
    }

    public async Task<Member?> MemberAsync(Guid accountId)
    {
        await using var scope = Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        return await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstOrDefaultAsync(
            db.Members.AsQueryable(), m => m.AccountId == accountId);
    }
}
