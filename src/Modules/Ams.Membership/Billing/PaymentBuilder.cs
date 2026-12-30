using System.Globalization;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.Stripe;

namespace Ams.Membership.Billing;

/// <summary>
/// Turns a paid Stripe invoice, its charge and balance transaction into a <see cref="Payment"/> row (M3.11). Pure: no I/O.
/// Field by field mapping in <c>docs/technical/payments-fiscal-data.md</c>.
/// </summary>
internal static class PaymentBuilder
{
    private const int ReceiptNumberMax = 100;
    private const int ReceiptUrlMax = 500;
    private const int PayerNameMax = 200;
    private const int PayerNifMax = 50;

    /// <summary>Stripe tax id types that hold a Spanish tax number, in order of preference.</summary>
    private static readonly string[] NifTypes = ["es_cif", "eu_vat"];

    public static Payment Build(Guid accountId, StripeInvoice invoice, StripeCharge? charge, StripeBalanceTransaction? balance, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var gross = (charge?.Amount ?? invoice.AmountPaid) / 100m;
        var fee = (balance?.Fee ?? 0) / 100m;
        var net = balance is null ? gross - fee : balance.Net / 100m;
        var tax = invoice.Tax / 100m;
        var (refunded, status) = BillingPlanner.ApplyRefund(gross, (charge?.AmountRefunded ?? 0) / 100m, BillingValues.PaymentPaid);
        var payer = charge?.BillingName ?? invoice.CustomerName;
        var receiptNumber = charge?.ReceiptNumber ?? invoice.Number;
        var receiptUrl = charge?.ReceiptUrl ?? invoice.HostedInvoiceUrl;
        return new Payment
        {
            Id = Guid.CreateVersion7(),
            AccountId = accountId,
            Kind = BillingValues.KindMembership,
            Source = BillingValues.SourceStripe,
            StripeInvoiceId = invoice.Id,
            StripeChargeId = charge?.Id,
            StripePaymentIntentId = charge?.PaymentIntentId ?? invoice.PaymentIntentId,
            StripeBalanceTransactionId = balance?.Id,
            ReceiptNumber = receiptNumber is { Length: > ReceiptNumberMax } ? receiptNumber[..ReceiptNumberMax] : receiptNumber,
            // A truncated URL would be a broken link: drop it instead (the hosted page can be rebuilt from the invoice id).
            ReceiptUrl = receiptUrl is { Length: > ReceiptUrlMax } ? null : receiptUrl,
            AmountGross = gross,
            StripeFee = fee,
            AmountNet = net,
            Currency = Currency(charge, invoice),
            TaxAmount = tax,
            // Stripe Tax off: total taxes are 0 and the rate stays null (not "0 %"). Gross includes the tax (tax-inclusive price).
            TaxRate = tax > 0m && gross > tax ? Math.Round(tax / (gross - tax) * 100m, 2) : null,
            RefundedAmount = refunded,
            RefundedAt = refunded > 0m ? now : null,
            PayerName = payer is { Length: > PayerNameMax } ? payer[..PayerNameMax] : payer,
            PayerNif = PayerNif(invoice),
            PaidAt = invoice.PaidAt ?? charge?.Created ?? now,
            Status = status,
            CreatedAt = now,
            UpdatedAt = now,
        };
    }

    /// <summary>
    /// True when the balance transaction is in another currency than the charge (a settlement conversion): fee and net are then
    /// in the settlement currency while gross stays in the charge currency. Stored as is; the caller logs it.
    /// </summary>
    public static bool IsCurrencyMismatch(StripeInvoice invoice, StripeCharge? charge, StripeBalanceTransaction? balance)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        return balance is not null
            && !string.Equals(balance.Currency, Currency(charge, invoice), StringComparison.OrdinalIgnoreCase);
    }

    private static string Currency(StripeCharge? charge, StripeInvoice invoice) =>
        (charge?.Currency ?? invoice.Currency).ToLower(CultureInfo.InvariantCulture);

    private static string? PayerNif(StripeInvoice invoice)
    {
        foreach (var type in NifTypes)
        {
            var id = invoice.CustomerTaxIds?.FirstOrDefault(t => string.Equals(t.Type, type, StringComparison.OrdinalIgnoreCase));
            if (id is not null)
            {
                var value = id.Value.Trim().ToUpper(CultureInfo.InvariantCulture);
                return value.Length is > 0 and <= PayerNifMax ? value : null;
            }
        }

        return null;
    }
}
