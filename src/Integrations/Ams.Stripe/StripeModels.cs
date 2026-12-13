using Ams.SharedKernel.Security;

namespace Ams.Stripe;

// Our own view of Stripe objects. No Stripe.net type leaks out of this assembly. Money is in minor units (euro cents).

/// <summary>Request to start a Checkout session in <c>subscription</c> mode for the membership price.</summary>
/// <param name="CustomerId">Existing Stripe customer (preferred).</param>
/// <param name="CustomerEmail">Only used when there is no <paramref name="CustomerId"/>.</param>
/// <param name="ClientReferenceId">The account id.</param>
/// <param name="Metadata">Copied to the session and to the subscription (<c>kind=membership</c>, <c>account_id</c>).</param>
/// <param name="SuccessUrl">May contain the <c>{CHECKOUT_SESSION_ID}</c> placeholder.</param>
/// <param name="CancelUrl">Where Stripe sends the member back when they leave Checkout.</param>
/// <param name="TrialEnd">Invitation to renew a manual membership: first charge on that day.</param>
/// <param name="PriceLookupKey">Null means <see cref="StripeOptions.PriceLookupKey"/>.</param>
/// <param name="IdempotencyKey">Optional idempotency key for safe retries.</param>
public sealed record CreateCheckoutSessionRequest(
    string? CustomerId,
    [property: Sensitive] string? CustomerEmail,
    string ClientReferenceId,
    IReadOnlyDictionary<string, string> Metadata,
    string SuccessUrl,
    string CancelUrl,
    DateTimeOffset? TrialEnd = null,
    string? PriceLookupKey = null,
    string? IdempotencyKey = null);

/// <summary>Request to create a Stripe customer (one per member account; guardian e-mail when the member is a minor).</summary>
public sealed record CreateCustomerRequest(
    [property: Sensitive] string Email,
    [property: Sensitive] string? Name,
    IReadOnlyDictionary<string, string> Metadata,
    string? IdempotencyKey = null);

/// <param name="Id">Customer id (<c>cus_...</c>).</param>
/// <param name="Email">Current e-mail of the customer; personal data.</param>
public sealed record StripeCustomer(string Id, [property: Sensitive] string? Email);

/// <param name="Id">Session id (<c>cs_...</c>).</param>
/// <param name="Url">Hosted Checkout URL while the session is open.</param>
/// <param name="Status"><c>open</c>, <c>complete</c> or <c>expired</c>.</param>
/// <param name="PaymentStatus"><c>paid</c>, <c>unpaid</c> or <c>no_payment_required</c>.</param>
/// <param name="CustomerId">Stripe customer, when known.</param>
/// <param name="SubscriptionId">Created subscription once complete.</param>
/// <param name="ClientReferenceId">The account id passed at creation.</param>
/// <param name="Metadata">Session metadata.</param>
/// <param name="CreatedAt">Creation time.</param>
/// <param name="ExpiresAt">Expiry time of the open session.</param>
public sealed record StripeCheckoutSession(
    string Id,
    string? Url,
    string Status,
    string PaymentStatus,
    string? CustomerId,
    string? SubscriptionId,
    string? ClientReferenceId,
    IReadOnlyDictionary<string, string> Metadata,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt);

/// <summary>
/// A subscription. <see cref="CurrentPeriodEnd"/> is read from the subscription items (API versions since
/// <c>2025-03-31.basil</c> removed it from the subscription itself, Q-006): the latest end among the items.
/// </summary>
/// <param name="Id">Subscription id (<c>sub_...</c>).</param>
/// <param name="CustomerId">Owner customer.</param>
/// <param name="Status"><c>trialing</c>, <c>active</c>, <c>past_due</c>, <c>canceled</c>, <c>unpaid</c>, <c>incomplete</c>, <c>incomplete_expired</c>, <c>paused</c>.</param>
/// <param name="CancelAtPeriodEnd">True when a cancellation is scheduled (<c>cancel_at_period_end</c>, or a <c>cancel_at</c> date as the Customer Portal sets it).</param>
/// <param name="CancelAt">Scheduled cancellation instant, if any.</param>
/// <param name="CanceledAt">When the cancellation was requested.</param>
/// <param name="EndedAt">When the subscription ended.</param>
/// <param name="CurrentPeriodStart">Start of the current billing period (from the items).</param>
/// <param name="CurrentPeriodEnd">End of the current billing period (from the items).</param>
/// <param name="TrialEnd">End of the trial, if any.</param>
/// <param name="LatestInvoiceId">Most recent invoice.</param>
/// <param name="PriceId">Price of the first item.</param>
/// <param name="Metadata">Subscription metadata (<c>kind</c>, <c>account_id</c>).</param>
public sealed record StripeSubscription(
    string Id,
    string CustomerId,
    string Status,
    bool CancelAtPeriodEnd,
    DateTimeOffset? CancelAt,
    DateTimeOffset? CanceledAt,
    DateTimeOffset? EndedAt,
    DateTimeOffset? CurrentPeriodStart,
    DateTimeOffset? CurrentPeriodEnd,
    DateTimeOffset? TrialEnd,
    string? LatestInvoiceId,
    string? PriceId,
    IReadOnlyDictionary<string, string> Metadata);

/// <summary>
/// An invoice. <see cref="PeriodStart"/>/<see cref="PeriodEnd"/> are the period of its first line (the service period the
/// member paid for), not the invoice creation dates. <see cref="PaymentIntentId"/> and <see cref="ChargeId"/> come from
/// the invoice payments (the <c>payment_intent</c> field no longer exists on invoices since <c>2025-03-31.basil</c>).
/// </summary>
/// <param name="Id">Invoice id (<c>in_...</c>).</param>
/// <param name="CustomerId">Customer.</param>
/// <param name="SubscriptionId">Subscription the invoice belongs to.</param>
/// <param name="Status"><c>draft</c>, <c>open</c>, <c>paid</c>, <c>uncollectible</c>, <c>void</c>.</param>
/// <param name="BillingReason"><c>subscription_create</c>, <c>subscription_cycle</c>, <c>subscription_update</c>, ...</param>
/// <param name="Currency">Lower-case ISO code.</param>
/// <param name="AmountDue">Amount due in minor units.</param>
/// <param name="AmountPaid">Amount paid in minor units.</param>
/// <param name="Tax">Total tax in minor units (0 when none).</param>
/// <param name="PeriodStart">Service period start (first line).</param>
/// <param name="PeriodEnd">Service period end (first line).</param>
/// <param name="PaidAt">When the invoice was paid.</param>
/// <param name="Number">Invoice number, when finalised.</param>
/// <param name="HostedInvoiceUrl">Stripe-hosted invoice page.</param>
/// <param name="PaymentIntentId">Payment intent that paid it.</param>
/// <param name="ChargeId">Charge that paid it (latest charge of the payment intent).</param>
/// <param name="CustomerName">Payer name as Stripe has it; personal data.</param>
/// <param name="Metadata">Invoice metadata.</param>
/// <param name="CustomerTaxIds">Tax ids of the customer as printed on the invoice (<c>customer_tax_ids</c>); null or empty when none.</param>
public sealed record StripeInvoice(
    string Id,
    string? CustomerId,
    string? SubscriptionId,
    string Status,
    string? BillingReason,
    string Currency,
    long AmountDue,
    long AmountPaid,
    long Tax,
    DateTimeOffset? PeriodStart,
    DateTimeOffset? PeriodEnd,
    DateTimeOffset? PaidAt,
    string? Number,
    string? HostedInvoiceUrl,
    string? PaymentIntentId,
    string? ChargeId,
    [property: Sensitive] string? CustomerName,
    IReadOnlyDictionary<string, string> Metadata,
    IReadOnlyList<StripeTaxId>? CustomerTaxIds = null);

/// <summary>A customer tax id on an invoice.</summary>
/// <param name="Type">Stripe tax id type, e.g. <c>es_cif</c> (Spanish NIF/CIF) or <c>eu_vat</c>.</param>
/// <param name="Value">The id as typed by the customer; personal data.</param>
public sealed record StripeTaxId(string Type, [property: Sensitive] string Value);

/// <param name="Id">Charge id (<c>ch_...</c>).</param>
/// <param name="PaymentIntentId">Payment intent.</param>
/// <param name="InvoiceId">Invoice, when the charge paid one.</param>
/// <param name="BalanceTransactionId">Balance transaction holding gross, fee and net.</param>
/// <param name="Status"><c>succeeded</c>, <c>pending</c> or <c>failed</c>.</param>
/// <param name="Paid">True when the charge succeeded.</param>
/// <param name="Amount">Charged amount in minor units.</param>
/// <param name="AmountRefunded">Refunded amount in minor units.</param>
/// <param name="Currency">Lower-case ISO code.</param>
/// <param name="Created">Charge creation time (the collection date).</param>
/// <param name="ReceiptNumber">Stripe receipt number (only when Stripe receipts are enabled), may be null.</param>
/// <param name="ReceiptUrl">Hosted receipt URL.</param>
/// <param name="BillingName">Name on the payment method; personal data.</param>
public sealed record StripeCharge(
    string Id,
    string? PaymentIntentId,
    string? InvoiceId,
    string? BalanceTransactionId,
    string Status,
    bool Paid,
    long Amount,
    long AmountRefunded,
    string Currency,
    DateTimeOffset Created,
    string? ReceiptNumber,
    string? ReceiptUrl,
    [property: Sensitive] string? BillingName);

/// <param name="Id">Balance transaction id (<c>txn_...</c>).</param>
/// <param name="Gross">Amount charged.</param>
/// <param name="Fee">Stripe fees.</param>
/// <param name="Net">Gross minus fees.</param>
/// <param name="Currency">Lower-case ISO code.</param>
/// <param name="Created">Creation time.</param>
public sealed record StripeBalanceTransaction(
    string Id,
    long Gross,
    long Fee,
    long Net,
    string Currency,
    DateTimeOffset Created);

/// <param name="Id">Portal session id.</param>
/// <param name="Url">One-time portal URL to redirect the member to.</param>
public sealed record StripeBillingPortalSession(string Id, string Url);

/// <summary>
/// A signature-verified webhook event. Handlers must not trust the embedded object: they re-read the subscription or
/// invoice from Stripe by <see cref="ObjectId"/> (order of delivery then does not matter).
/// </summary>
/// <param name="Id">Event id (<c>evt_...</c>), primary key of <c>stripe_events</c>.</param>
/// <param name="Type">Event type, e.g. <c>invoice.paid</c>.</param>
/// <param name="Created">Creation time at Stripe.</param>
/// <param name="LiveMode">True for live-mode events.</param>
/// <param name="ApiVersion">API version the event was rendered with (informational).</param>
/// <param name="ObjectType">Value of <c>data.object.object</c>, e.g. <c>invoice</c>.</param>
/// <param name="ObjectId">Value of <c>data.object.id</c>.</param>
/// <param name="Metadata"><c>data.object.metadata</c> (used to route on <c>kind</c>); empty when absent.</param>
/// <param name="Payload">The raw JSON body (stored in <c>stripe_events</c>).</param>
public sealed record StripeWebhookEvent(
    string Id,
    string Type,
    DateTimeOffset Created,
    bool LiveMode,
    string? ApiVersion,
    string ObjectType,
    string? ObjectId,
    IReadOnlyDictionary<string, string> Metadata,
    string Payload);

/// <summary>How a subscription is cancelled on Stripe.</summary>
public enum SubscriptionCancellation
{
    /// <summary>Keeps the subscription until the end of the paid period (<c>cancel_at_period_end = true</c>).</summary>
    AtPeriodEnd = 0,

    /// <summary>Cancels now, no proration and no refund.</summary>
    Immediately = 1,
}
