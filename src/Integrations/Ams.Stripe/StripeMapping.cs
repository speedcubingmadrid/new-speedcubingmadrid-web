using global::Stripe;
using global::Stripe.Checkout;

namespace Ams.Stripe;

/// <summary>Stripe.net objects to our DTOs. Written for <see cref="StripeApiVersion.Pinned"/> (Q-006).</summary>
internal static class StripeMapping
{
    private static readonly IReadOnlyDictionary<string, string> NoMetadata = new Dictionary<string, string>();

    public static StripeCheckoutSession Map(Session s) =>
        new(
            s.Id,
            s.Url,
            s.Status ?? "open",
            s.PaymentStatus ?? "unpaid",
            s.CustomerId,
            s.SubscriptionId,
            s.ClientReferenceId,
            Meta(s.Metadata),
            Utc(s.Created),
            Utc(s.ExpiresAt));

    /// <summary>
    /// <c>current_period_start/end</c> live on the subscription items since <c>2025-03-31.basil</c>: take the earliest start
    /// and the latest end among them (a membership subscription has exactly one item).
    /// </summary>
    public static StripeSubscription Map(Subscription s)
    {
        var items = s.Items?.Data ?? [];
        DateTimeOffset? start = items.Count == 0 ? null : items.Min(i => Utc(i.CurrentPeriodStart));
        DateTimeOffset? end = items.Count == 0 ? null : items.Max(i => Utc(i.CurrentPeriodEnd));
        return new StripeSubscription(
            s.Id,
            s.CustomerId,
            s.Status,
            // Flexible billing (the default of new accounts): the Customer Portal schedules the cancellation with a date and
            // leaves cancel_at_period_end false. Either one means "will not renew".
            s.CancelAtPeriodEnd || s.CancelAt is not null,
            Opt(s.CancelAt),
            Opt(s.CanceledAt),
            Opt(s.EndedAt),
            start,
            end,
            Opt(s.TrialEnd),
            s.LatestInvoiceId,
            items.FirstOrDefault()?.Price?.Id,
            Meta(s.Metadata));
    }

    /// <summary>The payment intent that paid the invoice, from <c>invoice.payments</c> (expanded).</summary>
    public static string? PaymentIntentId(Invoice invoice) =>
        invoice.Payments?.Data?
            .Where(p => string.Equals(p.Status, "paid", StringComparison.Ordinal))
            .Select(p => p.Payment?.PaymentIntentId)
            .FirstOrDefault(id => id is not null);

    public static StripeInvoice Map(Invoice i, string? paymentIntentId, string? chargeId)
    {
        var line = i.Lines?.Data?.FirstOrDefault();
        return new StripeInvoice(
            i.Id,
            i.CustomerId,
            i.Parent?.SubscriptionDetails?.SubscriptionId,
            i.Status ?? "draft",
            i.BillingReason,
            i.Currency,
            i.AmountDue,
            i.AmountPaid,
            i.TotalTaxes?.Sum(t => t.Amount) ?? 0,
            line?.Period is { } p ? Utc(p.Start) : null,
            line?.Period is { } q ? Utc(q.End) : null,
            Opt(i.StatusTransitions?.PaidAt),
            i.Number,
            i.HostedInvoiceUrl,
            paymentIntentId,
            chargeId,
            i.CustomerName,
            Meta(i.Metadata),
            i.CustomerTaxIds?.Where(t => !string.IsNullOrWhiteSpace(t.Value)).Select(t => new StripeTaxId(t.Type, t.Value)).ToList());
    }

    public static StripeCharge Map(Charge c) =>
        new(
            c.Id,
            c.PaymentIntentId,
            null,
            c.BalanceTransactionId,
            c.Status,
            c.Paid,
            c.Amount,
            c.AmountRefunded,
            c.Currency,
            Utc(c.Created),
            c.ReceiptNumber,
            c.ReceiptUrl,
            c.BillingDetails?.Name);

    public static StripeBalanceTransaction Map(BalanceTransaction t) =>
        new(t.Id, t.Amount, t.Fee, t.Net, t.Currency, Utc(t.Created));

    private static IReadOnlyDictionary<string, string> Meta(Dictionary<string, string>? metadata) =>
        metadata is null ? NoMetadata : new Dictionary<string, string>(metadata, StringComparer.Ordinal);

    private static DateTimeOffset Utc(DateTime value) => new(DateTime.SpecifyKind(value, DateTimeKind.Utc));

    private static DateTimeOffset? Opt(DateTime? value) => value is null ? null : Utc(value.Value);
}
