namespace Ams.Stripe;

/// <summary>
/// Everything the membership flow needs from Stripe (M3.4 to M3.6). Retrieval methods return <c>null</c> when Stripe says
/// the object does not exist (404); other failures throw <see cref="StripeGatewayException"/>. Implementations: real
/// (<c>Stripe.net</c>, pinned API version) and <see cref="Testing.FakeStripeGateway"/>.
/// </summary>
public interface IStripeGateway
{
    Task<string> CreateCustomerAsync(CreateCustomerRequest request, CancellationToken cancellationToken);

    /// <summary>Reads a customer (its current e-mail: the payer may have changed it in the portal).</summary>
    Task<StripeCustomer?> GetCustomerAsync(string customerId, CancellationToken cancellationToken);

    /// <summary>Checkout in <c>subscription</c> mode, card only, no promotion codes, <c>locale=es</c>, expires in 24 h.</summary>
    Task<StripeCheckoutSession> CreateSubscriptionCheckoutAsync(CreateCheckoutSessionRequest request, CancellationToken cancellationToken);

    Task<StripeCheckoutSession?> GetCheckoutSessionAsync(string sessionId, CancellationToken cancellationToken);

    Task<StripeSubscription?> GetSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken);

    Task<StripeInvoice?> GetInvoiceAsync(string invoiceId, CancellationToken cancellationToken);

    Task<StripeCharge?> GetChargeAsync(string chargeId, CancellationToken cancellationToken);

    Task<StripeBalanceTransaction?> GetBalanceTransactionAsync(string balanceTransactionId, CancellationToken cancellationToken);

    Task<StripeBillingPortalSession> CreatePortalSessionAsync(string customerId, CancellationToken cancellationToken);

    /// <summary>Cancels a subscription and returns it as Stripe left it.</summary>
    Task<StripeSubscription> CancelSubscriptionAsync(string subscriptionId, SubscriptionCancellation mode, CancellationToken cancellationToken);

    /// <summary>Undoes a scheduled cancellation (<c>cancel_at_period_end = false</c>) and returns the subscription as Stripe left it.</summary>
    Task<StripeSubscription> ResumeSubscriptionAsync(string subscriptionId, CancellationToken cancellationToken);

    /// <summary>
    /// Verifies <paramref name="signatureHeader"/> (<c>Stripe-Signature</c>) against the raw body and parses the event.
    /// </summary>
    /// <exception cref="StripeSignatureException">Missing, malformed, stale or wrong signature.</exception>
    StripeWebhookEvent ConstructWebhookEvent(string payload, string? signatureHeader);
}
