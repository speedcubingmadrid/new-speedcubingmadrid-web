using Microsoft.Extensions.Options;
using global::Stripe;
using global::Stripe.Checkout;

namespace Ams.Stripe;

/// <summary>
/// <see cref="IStripeGateway"/> on <c>Stripe.net</c>. The SDK sends its own pinned <c>Stripe-Version</c>
/// (<see cref="StripeApiVersion.Pinned"/>); mapping is written for that version (Q-006) and covered by fixture tests.
/// Uses one <see cref="StripeClient"/> (no static <c>StripeConfiguration.ApiKey</c>), created on first use.
/// </summary>
internal sealed class StripeGateway(IOptions<StripeOptions> options, TimeProvider timeProvider) : IStripeGateway
{
    private readonly StripeOptions _options = options.Value;
    private readonly Lazy<StripeClient> _client = new(() =>
    {
        var o = options.Value;
        if (string.IsNullOrWhiteSpace(o.SecretKey))
        {
            throw new StripeNotConfiguredException("Stripe:SecretKey");
        }

        return new StripeClient(new StripeClientOptions
        {
            ApiKey = o.SecretKey,
            HttpClient = new SystemNetHttpClient(maxNetworkRetries: o.MaxNetworkRetries),
        });
    });

    public async Task<string> CreateCustomerAsync(CreateCustomerRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var customer = await Call(() => _client.Value.V1.Customers.CreateAsync(
            new CustomerCreateOptions
            {
                Email = request.Email,
                Name = request.Name,
                Metadata = ToDictionary(request.Metadata),
                PreferredLocales = ["es"],
            },
            RequestOptionsFor(request.IdempotencyKey),
            cancellationToken)).ConfigureAwait(false);
        return customer.Id;
    }

    public Task<StripeCustomer?> GetCustomerAsync(string customerId, CancellationToken cancellationToken) =>
        GetOrNull(async () =>
        {
            var customer = await _client.Value.V1.Customers.GetAsync(customerId, null, null, cancellationToken).ConfigureAwait(false);
            return new StripeCustomer(customer.Id, customer.Email);
        });

    public async Task<StripeCheckoutSession> CreateSubscriptionCheckoutAsync(CreateCheckoutSessionRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var lookupKey = request.PriceLookupKey ?? _options.PriceLookupKey;
        var prices = await Call(() => _client.Value.V1.Prices.ListAsync(
            new PriceListOptions { LookupKeys = [lookupKey], Active = true, Limit = 1 }, null, cancellationToken)).ConfigureAwait(false);
        var price = prices.Data.FirstOrDefault()
            ?? throw new StripeGatewayException($"No active Stripe price with lookup key '{lookupKey}'.");

        var metadata = ToDictionary(request.Metadata);
        var create = new SessionCreateOptions
        {
            Mode = "subscription",
            Locale = "es",
            AllowPromotionCodes = false,
            ClientReferenceId = request.ClientReferenceId,
            Metadata = metadata,
            LineItems = [new SessionLineItemOptions { Price = price.Id, Quantity = 1 }],
            SubscriptionData = new SessionSubscriptionDataOptions
            {
                Metadata = metadata,
                TrialEnd = request.TrialEnd?.UtcDateTime,
            },
            SuccessUrl = request.SuccessUrl,
            CancelUrl = request.CancelUrl,
            ExpiresAt = timeProvider.GetUtcNow().UtcDateTime.AddHours(24).AddMinutes(-1), // Stripe caps at 24 h from creation
        };
        create.AddExtraParam("payment_method_types[0]", "card"); // card only (the typed option no longer exists in this SDK)
        if (!string.IsNullOrEmpty(request.CustomerId))
        {
            create.Customer = request.CustomerId;
        }
        else if (!string.IsNullOrEmpty(request.CustomerEmail))
        {
            create.CustomerEmail = request.CustomerEmail;
        }

        var session = await Call(() => _client.Value.V1.Checkout.Sessions.CreateAsync(
            create, RequestOptionsFor(request.IdempotencyKey), cancellationToken)).ConfigureAwait(false);
        return StripeMapping.Map(session);
    }

    public Task<StripeCheckoutSession?> GetCheckoutSessionAsync(string sessionId, CancellationToken cancellationToken) =>
        GetOrNull(async () => StripeMapping.Map(await _client.Value.V1.Checkout.Sessions.GetAsync(sessionId, null, null, cancellationToken).ConfigureAwait(false)));

    public Task<StripeSubscription?> GetSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken) =>
        GetOrNull(async () => StripeMapping.Map(await _client.Value.V1.Subscriptions.GetAsync(subscriptionId, null, null, cancellationToken).ConfigureAwait(false)));

    public Task<StripeInvoice?> GetInvoiceAsync(string invoiceId, CancellationToken cancellationToken) =>
        GetOrNull(async () =>
        {
            var invoice = await _client.Value.V1.Invoices.GetAsync(
                invoiceId, new InvoiceGetOptions { Expand = ["payments"] }, null, cancellationToken).ConfigureAwait(false);
            var paymentIntentId = StripeMapping.PaymentIntentId(invoice);
            string? chargeId = null;
            if (paymentIntentId is not null)
            {
                var intent = await _client.Value.V1.PaymentIntents.GetAsync(paymentIntentId, null, null, cancellationToken).ConfigureAwait(false);
                chargeId = intent.LatestChargeId;
            }

            return StripeMapping.Map(invoice, paymentIntentId, chargeId);
        });

    public Task<StripeCharge?> GetChargeAsync(string chargeId, CancellationToken cancellationToken) =>
        GetOrNull(async () => StripeMapping.Map(await _client.Value.V1.Charges.GetAsync(chargeId, null, null, cancellationToken).ConfigureAwait(false)));

    public Task<StripeBalanceTransaction?> GetBalanceTransactionAsync(string balanceTransactionId, CancellationToken cancellationToken) =>
        GetOrNull(async () => StripeMapping.Map(await _client.Value.V1.BalanceTransactions.GetAsync(balanceTransactionId, null, null, cancellationToken).ConfigureAwait(false)));

    public async Task<StripeBillingPortalSession> CreatePortalSessionAsync(string customerId, CancellationToken cancellationToken)
    {
        var session = await Call(() => _client.Value.V1.BillingPortal.Sessions.CreateAsync(
            new global::Stripe.BillingPortal.SessionCreateOptions
            {
                Customer = customerId,
                ReturnUrl = _options.PortalReturnUrl,
                Locale = "es",
            },
            null,
            cancellationToken)).ConfigureAwait(false);
        return new StripeBillingPortalSession(session.Id, session.Url);
    }

    public async Task<StripeSubscription> CancelSubscriptionAsync(string subscriptionId, SubscriptionCancellation mode, CancellationToken cancellationToken)
    {
        var subscription = mode == SubscriptionCancellation.AtPeriodEnd
            ? await Call(() => _client.Value.V1.Subscriptions.UpdateAsync(
                subscriptionId, new SubscriptionUpdateOptions { CancelAtPeriodEnd = true }, null, cancellationToken)).ConfigureAwait(false)
            : await Call(() => _client.Value.V1.Subscriptions.CancelAsync(
                subscriptionId, new SubscriptionCancelOptions { Prorate = false, InvoiceNow = false }, null, cancellationToken)).ConfigureAwait(false);
        return StripeMapping.Map(subscription);
    }

    public async Task<StripeSubscription> ResumeSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken)
    {
        var subscription = await Call(() => _client.Value.V1.Subscriptions.UpdateAsync(
            subscriptionId, new SubscriptionUpdateOptions { CancelAtPeriodEnd = false }, null, cancellationToken)).ConfigureAwait(false);
        return StripeMapping.Map(subscription);
    }

    public StripeWebhookEvent ConstructWebhookEvent(string payload, string? signatureHeader) =>
        StripeWebhookParser.Construct(payload, signatureHeader, _options.WebhookSecret, _options.WebhookToleranceSeconds, timeProvider.GetUtcNow());

    private static RequestOptions? RequestOptionsFor(string? idempotencyKey) =>
        string.IsNullOrEmpty(idempotencyKey) ? null : new RequestOptions { IdempotencyKey = idempotencyKey };

    private static Dictionary<string, string> ToDictionary(IReadOnlyDictionary<string, string> source) =>
        source.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    private static async Task<T?> GetOrNull<T>(Func<Task<T>> call) where T : class
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (StripeException ex) when (ex.HttpStatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return null;
        }
        catch (StripeException ex)
        {
            throw Wrap(ex);
        }
    }

    private static async Task<T> Call<T>(Func<Task<T>> call)
    {
        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (StripeException ex)
        {
            throw Wrap(ex);
        }
    }

    private static StripeGatewayException Wrap(StripeException ex) =>
        new($"Stripe call failed ({(int)ex.HttpStatusCode}, {ex.StripeError?.Code ?? ex.StripeError?.Type ?? "unknown"}).", ex, ex.StripeError?.Code, (int)ex.HttpStatusCode);
}
