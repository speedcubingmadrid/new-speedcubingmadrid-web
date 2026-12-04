using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using global::Stripe;

namespace Ams.Stripe.Testing;

/// <summary>
/// In-memory, deterministic <see cref="IStripeGateway"/> for tests and for the local dev simulator (no network, no keys).
/// Ids are sequential per instance (<c>cs_test_1</c>, <c>sub_test_1</c>, ...). Time comes from the injected <see cref="TimeProvider"/>.
/// Webhooks are signed with the real Stripe algorithm and <see cref="WebhookSecret"/>: use <see cref="SignWebhook"/> to
/// produce a valid <c>Stripe-Signature</c>. The membership fee defaults to 10.00 EUR and the Stripe fee to 0.25 EUR.
/// </summary>
/// <remarks>
/// Safe to share as a singleton between concurrent requests: the stores are concurrent dictionaries and every
/// read-modify-write helper runs under one lock. The configuration properties are meant to be set once at start-up.
/// </remarks>
public sealed class FakeStripeGateway(TimeProvider? timeProvider = null) : IStripeGateway
{
    public const string DefaultWebhookSecret = "whsec_fake_secret";

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, StripeCheckoutSession> _sessions = new();
    private readonly ConcurrentDictionary<string, StripeSubscription> _subscriptions = new();
    private readonly ConcurrentDictionary<string, StripeInvoice> _invoices = new();
    private readonly ConcurrentDictionary<string, StripeCharge> _charges = new();
    private readonly ConcurrentDictionary<string, StripeBalanceTransaction> _balanceTransactions = new();
    private readonly ConcurrentDictionary<string, CreateCustomerRequest> _customers = new();
    private readonly ConcurrentDictionary<string, CreateCheckoutSessionRequest> _requestsBySession = new();
    private readonly ConcurrentQueue<string> _calls = new();
    private readonly ConcurrentQueue<CreateCheckoutSessionRequest> _checkoutRequests = new();
    private readonly Lock _gate = new();
    private int _counter;

    public string WebhookSecret { get; set; } = DefaultWebhookSecret;

    /// <summary>Membership fee in cents used by <see cref="CompleteCheckout"/> and <see cref="Renew"/>.</summary>
    public long FeeCents { get; set; } = 1000;

    /// <summary>Stripe fee in cents.</summary>
    public long StripeFeeCents { get; set; } = 25;

    /// <summary>
    /// When set, checkout URLs are <c>{CheckoutBaseUrl}/{sessionId}</c> (the dev simulator page); otherwise they point to a
    /// fake Stripe host.
    /// </summary>
    public string? CheckoutBaseUrl { get; set; }

    /// <summary>When set, portal URLs are <c>{PortalBaseUrl}/{customerId}</c> (the dev simulator page).</summary>
    public string? PortalBaseUrl { get; set; }

    /// <summary>
    /// Inserted in every generated id (<c>cs_test_{IdNamespace}1</c>), set to a random value by the dev simulator and by test hosts that share a database, so that ids of a
    /// previous run, still stored in the development database, never collide with the ones of this run.
    /// </summary>
    public string IdNamespace { get; set; } = string.Empty;

    /// <summary>When set, every gateway call (not <see cref="ConstructWebhookEvent"/>) throws it.</summary>
    public Exception? FailWith { get; set; }

    /// <summary>Names of the gateway methods called so far, in order.</summary>
    public IReadOnlyCollection<string> Calls => _calls.ToArray();

    public IReadOnlyCollection<CreateCheckoutSessionRequest> CheckoutRequests => _checkoutRequests.ToArray();

    public IReadOnlyDictionary<string, StripeSubscription> Subscriptions => _subscriptions;

    public IReadOnlyDictionary<string, StripeInvoice> Invoices => _invoices;

    public IReadOnlyDictionary<string, StripeCheckoutSession> Sessions => _sessions;

    public IReadOnlyDictionary<string, StripeCharge> Charges => _charges;

    // ---- IStripeGateway ----

    public Task<string> CreateCustomerAsync(CreateCustomerRequest request, CancellationToken cancellationToken)
    {
        Enter(nameof(CreateCustomerAsync), cancellationToken);
        var id = Next("cus_test");
        _customers[id] = request;
        return Task.FromResult(id);
    }

    public Task<StripeCustomer?> GetCustomerAsync(string customerId, CancellationToken cancellationToken)
    {
        Enter(nameof(GetCustomerAsync), cancellationToken);
        return Task.FromResult(_customers.TryGetValue(customerId, out var request) ? new StripeCustomer(customerId, request.Email) : null);
    }

    /// <summary>Test helper: changes the e-mail of a customer, as the payer would in the portal.</summary>
    public void SetCustomerEmail(string customerId, string email) =>
        _customers.AddOrUpdate(
            customerId,
            _ => new CreateCustomerRequest(email, null, new Dictionary<string, string>()),
            (_, current) => current with { Email = email });

    public Task<StripeCheckoutSession> CreateSubscriptionCheckoutAsync(CreateCheckoutSessionRequest request, CancellationToken cancellationToken)
    {
        Enter(nameof(CreateSubscriptionCheckoutAsync), cancellationToken);
        ArgumentNullException.ThrowIfNull(request);
        _checkoutRequests.Enqueue(request);
        var now = _time.GetUtcNow();
        var id = Next("cs_test");
        var url = CheckoutBaseUrl is { Length: > 0 } baseUrl
            ? $"{baseUrl.TrimEnd('/')}/{id}"
            : $"https://checkout.stripe.test/c/pay/{id}";
        var session = new StripeCheckoutSession(
            id,
            url,
            "open",
            "unpaid",
            request.CustomerId,
            null,
            request.ClientReferenceId,
            request.Metadata,
            now,
            now.AddHours(24));
        _sessions[id] = session;
        _requestsBySession[id] = request;
        return Task.FromResult(session);
    }

    public Task<StripeCheckoutSession?> GetCheckoutSessionAsync(string sessionId, CancellationToken cancellationToken) =>
        Get(nameof(GetCheckoutSessionAsync), _sessions, sessionId, cancellationToken);

    public Task<StripeSubscription?> GetSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken) =>
        Get(nameof(GetSubscriptionAsync), _subscriptions, subscriptionId, cancellationToken);

    public Task<StripeInvoice?> GetInvoiceAsync(string invoiceId, CancellationToken cancellationToken) =>
        Get(nameof(GetInvoiceAsync), _invoices, invoiceId, cancellationToken);

    public Task<StripeCharge?> GetChargeAsync(string chargeId, CancellationToken cancellationToken) =>
        Get(nameof(GetChargeAsync), _charges, chargeId, cancellationToken);

    public Task<StripeBalanceTransaction?> GetBalanceTransactionAsync(string balanceTransactionId, CancellationToken cancellationToken) =>
        Get(nameof(GetBalanceTransactionAsync), _balanceTransactions, balanceTransactionId, cancellationToken);

    public Task<StripeBillingPortalSession> CreatePortalSessionAsync(string customerId, CancellationToken cancellationToken)
    {
        Enter(nameof(CreatePortalSessionAsync), cancellationToken);
        var id = Next("bps_test");
        var url = PortalBaseUrl is { Length: > 0 } baseUrl
            ? $"{baseUrl.TrimEnd('/')}/{customerId}"
            : $"https://billing.stripe.test/p/session/{id}?customer={customerId}";
        return Task.FromResult(new StripeBillingPortalSession(id, url));
    }

    public Task<StripeSubscription> CancelSubscriptionAsync(string subscriptionId, SubscriptionCancellation mode, CancellationToken cancellationToken)
    {
        Enter(nameof(CancelSubscriptionAsync), cancellationToken);
        lock (_gate)
        {
            if (!_subscriptions.TryGetValue(subscriptionId, out var sub))
            {
                throw new StripeGatewayException("No such subscription.", httpStatus: 404);
            }

            var now = _time.GetUtcNow();
            var updated = mode == SubscriptionCancellation.AtPeriodEnd
                ? sub with { CancelAtPeriodEnd = true, CancelAt = sub.CurrentPeriodEnd, CanceledAt = now }
                : sub with { Status = "canceled", CanceledAt = now, EndedAt = now };
            _subscriptions[subscriptionId] = updated;
            return Task.FromResult(updated);
        }
    }

    public Task<StripeSubscription> ResumeSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken)
    {
        Enter(nameof(ResumeSubscriptionAsync), cancellationToken);
        lock (_gate)
        {
            if (!_subscriptions.ContainsKey(subscriptionId))
            {
                throw new StripeGatewayException("No such subscription.", httpStatus: 404);
            }

            return Task.FromResult(Reactivate(subscriptionId));
        }
    }

    public StripeWebhookEvent ConstructWebhookEvent(string payload, string? signatureHeader) =>
        StripeWebhookParser.Construct(payload, signatureHeader, WebhookSecret, 300, _time.GetUtcNow());

    // ---- scripting helpers for tests and the simulator ----

    /// <summary>Valid <c>Stripe-Signature</c> header for <paramref name="payload"/> at the fake clock.</summary>
    public string SignWebhook(string payload) =>
        EventUtility.GenerateSignatureHeader(payload, WebhookSecret, _time.GetUtcNow().ToUnixTimeSeconds());

    /// <summary>
    /// Simulates the member paying the Checkout: the session becomes <c>complete</c> and a customer, an active subscription
    /// (12 months from now) and a paid first invoice, charge and balance transaction appear.
    /// </summary>
    /// <returns>The ids created, to build webhook payloads with <see cref="BuildEvent"/>.</returns>
    public CompletedCheckout CompleteCheckout(string sessionId, string? payerName = null)
    {
        lock (_gate)
        {
            var session = _sessions.TryGetValue(sessionId, out var s) ? s : throw new InvalidOperationException($"Unknown session {sessionId}.");
            var now = _time.GetUtcNow();
            var customerId = session.CustomerId ?? Next("cus_test");
            var subId = Next("sub_test");
            var end = now.AddYears(1);
            var (invoice, charge, _) = NewPaidInvoice(customerId, subId, "subscription_create", now, end, payerName);
            _subscriptions[subId] = new StripeSubscription(
                subId, customerId, "active", false, null, null, null, now, end, null, invoice.Id, "price_test_membership_yearly", session.Metadata);
            _sessions[sessionId] = session with { Status = "complete", PaymentStatus = "paid", CustomerId = customerId, SubscriptionId = subId, Url = null };
            return new CompletedCheckout(sessionId, customerId, subId, invoice.Id, charge.Id, charge.BalanceTransactionId!);
        }
    }

    /// <summary>Simulates the yearly renewal: new paid invoice and the subscription period moves 12 months on.</summary>
    public StripeInvoice Renew(string subscriptionId, string? payerName = null)
    {
        lock (_gate)
        {
            var sub = _subscriptions[subscriptionId];
            var start = sub.CurrentPeriodEnd ?? _time.GetUtcNow();
            var end = start.AddYears(1);
            var (invoice, _, _) = NewPaidInvoice(sub.CustomerId, subscriptionId, "subscription_cycle", start, end, payerName);
            _subscriptions[subscriptionId] = sub with { CurrentPeriodStart = start, CurrentPeriodEnd = end, LatestInvoiceId = invoice.Id, Status = "active" };
            return invoice;
        }
    }

    /// <summary>
    /// Simulates a failed renewal: the subscription becomes <c>past_due</c>. Returns the open <c>subscription_cycle</c>
    /// invoice that could not be collected, which is what <c>invoice.payment_failed</c> refers to.
    /// </summary>
    public StripeInvoice FailPayment(string subscriptionId)
    {
        lock (_gate)
        {
            var sub = _subscriptions[subscriptionId];
            var start = sub.CurrentPeriodEnd ?? _time.GetUtcNow();
            var invoiceId = Next("in_test");
            var invoice = new StripeInvoice(
                invoiceId, sub.CustomerId, subscriptionId, "open", "subscription_cycle", "eur", FeeCents, 0, 0, start, start.AddYears(1), null,
                null, $"https://invoice.stripe.test/i/{invoiceId}", null, null, null, new Dictionary<string, string>());
            _invoices[invoiceId] = invoice;
            _subscriptions[subscriptionId] = sub with { Status = "past_due", LatestInvoiceId = invoiceId };
            return invoice;
        }
    }

    /// <summary>Undoes a scheduled cancellation (the member reactivated in the portal).</summary>
    public StripeSubscription Reactivate(string subscriptionId)
    {
        lock (_gate)
        {
            var updated = _subscriptions[subscriptionId] with { CancelAtPeriodEnd = false, CancelAt = null, CanceledAt = null };
            _subscriptions[subscriptionId] = updated;
            return updated;
        }
    }

    /// <summary>Refunds <paramref name="amountCents"/> of a charge (cumulative with earlier refunds, capped at the charge).</summary>
    public StripeCharge Refund(string chargeId, long amountCents)
    {
        lock (_gate)
        {
            var charge = _charges[chargeId];
            var updated = charge with { AmountRefunded = Math.Min(charge.Amount, charge.AmountRefunded + amountCents) };
            _charges[chargeId] = updated;
            return updated;
        }
    }

    /// <summary>The most recent subscription of a customer (what the portal manages), if any.</summary>
    public StripeSubscription? SubscriptionOf(string customerId) =>
        _subscriptions.Values
            .Where(s => s.CustomerId == customerId)
            .OrderByDescending(s => s.CurrentPeriodStart)
            .FirstOrDefault();

    /// <summary>The request a checkout session was created with (success and cancel URLs), when the session came from this fake.</summary>
    public CreateCheckoutSessionRequest? CheckoutRequestOf(string sessionId) =>
        _requestsBySession.TryGetValue(sessionId, out var request) ? request : null;

    /// <summary>Replaces (or adds) a subscription, for tests that need an exact state.</summary>
    public void SetSubscription(StripeSubscription subscription) => _subscriptions[subscription.Id] = subscription;

    /// <summary>Replaces (or adds) an invoice.</summary>
    public void SetInvoice(StripeInvoice invoice) => _invoices[invoice.Id] = invoice;

    /// <summary>Replaces (or adds) a charge, e.g. after a refund.</summary>
    public void SetCharge(StripeCharge charge) => _charges[charge.Id] = charge;

    /// <summary>Replaces (or adds) a balance transaction, e.g. one settled in another currency.</summary>
    public void SetBalanceTransaction(StripeBalanceTransaction balance) => _balanceTransactions[balance.Id] = balance;

    /// <summary>Marks a session as expired (24 h without payment).</summary>
    public void ExpireCheckout(string sessionId)
    {
        lock (_gate)
        {
            _sessions[sessionId] = _sessions[sessionId] with { Status = "expired", Url = null };
        }
    }

    /// <summary>Builds a Stripe-shaped event JSON for the given object, to feed <see cref="ConstructWebhookEvent"/>.</summary>
    public string BuildEvent(string eventId, string type, string objectType, string objectId, IReadOnlyDictionary<string, string>? metadata = null)
    {
        var obj = new Dictionary<string, object?>
        {
            ["id"] = objectId,
            ["object"] = objectType,
            ["metadata"] = metadata ?? new Dictionary<string, string>(),
        };
        var evt = new Dictionary<string, object?>
        {
            ["id"] = eventId,
            ["object"] = "event",
            ["api_version"] = StripeApiVersion.Pinned,
            ["created"] = _time.GetUtcNow().ToUnixTimeSeconds(),
            ["livemode"] = false,
            ["type"] = type,
            ["data"] = new Dictionary<string, object?> { ["object"] = obj },
        };
        return JsonSerializer.Serialize(evt);
    }

    /// <summary>
    /// Builds a parsed, unsigned webhook event for in-process delivery (the dev simulator hands it straight to the webhook
    /// processor). <paramref name="eventId"/> defaults to a random id so events of different runs never collide.
    /// </summary>
    public StripeWebhookEvent BuildWebhookEvent(
        string type, string objectType, string objectId, IReadOnlyDictionary<string, string>? metadata = null, string? eventId = null) =>
        StripeWebhookParser.Parse(BuildEvent(eventId ?? $"evt_sim_{Guid.NewGuid():N}", type, objectType, objectId, metadata));

    // ---- internals ----

    private (StripeInvoice Invoice, StripeCharge Charge, StripeBalanceTransaction Balance) NewPaidInvoice(
        string customerId, string subscriptionId, string reason, DateTimeOffset start, DateTimeOffset end, string? payerName)
    {
        var now = _time.GetUtcNow();
        var invoiceId = Next("in_test");
        var intentId = Next("pi_test");
        var chargeId = Next("ch_test");
        var txnId = Next("txn_test");
        var balance = new StripeBalanceTransaction(txnId, FeeCents, StripeFeeCents, FeeCents - StripeFeeCents, "eur", now);
        var charge = new StripeCharge(chargeId, intentId, invoiceId, txnId, "succeeded", true, FeeCents, 0, "eur", now, null, $"https://pay.stripe.test/receipts/{chargeId}", payerName);
        var invoice = new StripeInvoice(
            invoiceId, customerId, subscriptionId, "paid", reason, "eur", FeeCents, FeeCents, 0, start, end, now,
            $"FAKE-{_counter.ToString(CultureInfo.InvariantCulture)}", $"https://invoice.stripe.test/i/{invoiceId}", intentId, chargeId, payerName,
            new Dictionary<string, string>());
        _balanceTransactions[txnId] = balance;
        _charges[chargeId] = charge;
        _invoices[invoiceId] = invoice;
        return (invoice, charge, balance);
    }

    private string Next(string prefix) => $"{prefix}_{IdNamespace}{Interlocked.Increment(ref _counter).ToString(CultureInfo.InvariantCulture)}";

    private void Enter(string call, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _calls.Enqueue(call);
        if (FailWith is not null)
        {
            throw FailWith;
        }
    }

    private Task<T?> Get<T>(string call, ConcurrentDictionary<string, T> store, string id, CancellationToken cancellationToken)
        where T : class
    {
        Enter(call, cancellationToken);
        return Task.FromResult(store.TryGetValue(id, out var value) ? value : null);
    }
}

/// <summary>Ids created by <see cref="FakeStripeGateway.CompleteCheckout"/>.</summary>
public sealed record CompletedCheckout(
    string SessionId,
    string CustomerId,
    string SubscriptionId,
    string InvoiceId,
    string ChargeId,
    string BalanceTransactionId);
