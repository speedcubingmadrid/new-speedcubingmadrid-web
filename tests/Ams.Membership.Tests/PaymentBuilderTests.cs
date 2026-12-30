using Ams.Membership.Billing;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.Stripe;

namespace Ams.Membership.Tests;

public sealed class PaymentBuilderTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly Dictionary<string, string> NoMeta = [];

    private static StripeInvoice Invoice(long tax = 0, IReadOnlyList<StripeTaxId>? taxIds = null, string? number = "INV-1", string? hosted = "https://inv.test/1", string? name = "Cliente Factura") =>
        new("in_1", "cus_1", "sub_1", "paid", "subscription_create", "eur", 1000, 1000, tax, Now, Now.AddYears(1), Now, number, hosted, "pi_1", "ch_1", name, NoMeta, taxIds);

    private static StripeCharge Charge(long amount = 1000, long refunded = 0, string currency = "eur", string? receipt = "R-1", string? url = "https://r.test/1", string? name = "Ana") =>
        new("ch_1", "pi_1", "in_1", "txn_1", "succeeded", true, amount, refunded, currency, Now, receipt, url, name);

    private static StripeBalanceTransaction Balance(long fee = 25, string currency = "eur") =>
        new("txn_1", 1000, fee, 1000 - fee, currency, Now);

    [Fact]
    public void Cents_become_euros_without_rounding_loss()
    {
        var payment = PaymentBuilder.Build(Guid.NewGuid(), Invoice(), Charge(1099), Balance(fee: 31), Now);

        Assert.Equal(10.99m, payment.AmountGross);
        Assert.Equal(0.31m, payment.StripeFee);
        Assert.Equal(9.69m, payment.AmountNet); // net comes from Stripe (1000 - 31), not from gross - fee
        Assert.Equal("eur", payment.Currency);
    }

    [Fact]
    public void Without_stripe_tax_the_tax_rate_is_null_and_tax_zero()
    {
        var payment = PaymentBuilder.Build(Guid.NewGuid(), Invoice(), Charge(), Balance(), Now);

        Assert.Equal(0m, payment.TaxAmount);
        Assert.Null(payment.TaxRate);
    }

    [Fact]
    public void With_tax_the_rate_is_derived_from_the_tax_inclusive_gross()
    {
        var payment = PaymentBuilder.Build(Guid.NewGuid(), Invoice(tax: 174), Charge(1000), Balance(), Now);

        Assert.Equal(1.74m, payment.TaxAmount);
        Assert.Equal(21.07m, payment.TaxRate); // 1.74 / (10.00 - 1.74)
    }

    [Fact]
    public void Partial_and_full_refunds_leave_fee_and_net_as_charged()
    {
        var partial = PaymentBuilder.Build(Guid.NewGuid(), Invoice(), Charge(refunded: 400), Balance(), Now);
        var full = PaymentBuilder.Build(Guid.NewGuid(), Invoice(), Charge(refunded: 1000), Balance(), Now);

        Assert.Equal((4m, BillingValues.PaymentPartiallyRefunded), (partial.RefundedAmount, partial.Status));
        Assert.Equal((10m, BillingValues.PaymentRefunded), (full.RefundedAmount, full.Status));
        Assert.Equal((0.25m, 9.75m), (full.StripeFee, full.AmountNet)); // Stripe does not return its fee on refunds
        Assert.Equal((Now, Now), (partial.RefundedAt, full.RefundedAt));
        Assert.Null(PaymentBuilder.Build(Guid.NewGuid(), Invoice(), Charge(), Balance(), Now).RefundedAt);
    }

    [Fact]
    public void A_missing_balance_transaction_means_no_fee_and_net_equals_gross()
    {
        var payment = PaymentBuilder.Build(Guid.NewGuid(), Invoice(), Charge(), null, Now);

        Assert.Equal((0m, 10m, null), (payment.StripeFee, payment.AmountNet, payment.StripeBalanceTransactionId));
    }

    [Fact]
    public void A_balance_in_another_currency_is_flagged_and_stored_as_is()
    {
        var balance = Balance(currency: "usd");
        var payment = PaymentBuilder.Build(Guid.NewGuid(), Invoice(), Charge(), balance, Now);

        Assert.True(PaymentBuilder.IsCurrencyMismatch(Invoice(), Charge(), balance));
        Assert.False(PaymentBuilder.IsCurrencyMismatch(Invoice(), Charge(), Balance()));
        Assert.False(PaymentBuilder.IsCurrencyMismatch(Invoice(), Charge(), null));
        Assert.Equal("eur", payment.Currency);
        Assert.Equal(9.75m, payment.AmountNet);
    }

    [Fact]
    public void Payer_nif_comes_from_the_invoice_tax_ids_normalised_and_prefers_es_cif()
    {
        var ids = new List<StripeTaxId> { new("eu_vat", "ES99999999R"), new("es_cif", " 12345678z ") };
        Assert.Equal("12345678Z", PaymentBuilder.Build(Guid.NewGuid(), Invoice(taxIds: ids), Charge(), Balance(), Now).PayerNif);
        Assert.Equal("ES99999999R", PaymentBuilder.Build(Guid.NewGuid(), Invoice(taxIds: [ids[0]]), Charge(), Balance(), Now).PayerNif);
        Assert.Null(PaymentBuilder.Build(Guid.NewGuid(), Invoice(taxIds: [new StripeTaxId("us_ein", "12-3456789")]), Charge(), Balance(), Now).PayerNif);
        Assert.Null(PaymentBuilder.Build(Guid.NewGuid(), Invoice(), Charge(), Balance(), Now).PayerNif);
    }

    [Fact]
    public void Receipt_and_payer_fall_back_to_the_invoice_and_oversized_values_are_cut()
    {
        var fallback = PaymentBuilder.Build(Guid.NewGuid(), Invoice(), Charge(receipt: null, url: null, name: null), Balance(), Now);
        Assert.Equal(("INV-1", "https://inv.test/1", "Cliente Factura"), (fallback.ReceiptNumber, fallback.ReceiptUrl, fallback.PayerName));

        var huge = PaymentBuilder.Build(Guid.NewGuid(), Invoice(), Charge(receipt: new string('9', 300), url: "https://x.test/" + new string('a', 600), name: new string('N', 300)), Balance(), Now);
        Assert.Equal(100, huge.ReceiptNumber!.Length);
        Assert.Null(huge.ReceiptUrl);
        Assert.Equal(200, huge.PayerName!.Length);
    }

    [Fact]
    public void Paid_date_prefers_the_invoice_then_the_charge()
    {
        var invoice = Invoice() with { PaidAt = null };
        Assert.Equal(Now, PaymentBuilder.Build(Guid.NewGuid(), invoice, Charge(), Balance(), Now.AddDays(5)).PaidAt);
    }
}
