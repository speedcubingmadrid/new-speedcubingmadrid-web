using System.Net;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.Stripe;
using Ams.Stripe.Testing;
using Microsoft.EntityFrameworkCore;

namespace Ams.Api.IntegrationTests.Membership;

/// <summary>M3.5: <c>POST /webhooks/stripe</c> against a real PostgreSQL with the fake Stripe gateway.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class WebhookTests(ApiFixture fixture)
{
    private BillingHost Host => BillingHost.Plain(fixture);

    private static CancellationToken Ct => CancellationToken.None;

    /// <summary>Account + checkout completed on the fake. Nothing is posted yet.</summary>
    private async Task<(Guid Account, StripeCheckoutSession Session, CompletedCheckout Done)> PaidCheckoutAsync()
    {
        var account = await Host.NewAccountAsync();
        var session = await Host.StartCheckoutAsync(account);
        var done = Host.Fake.CompleteCheckout(session.Id, "Ana García");
        return (account, session, done);
    }

    private async Task JoinAsync(StripeCheckoutSession session, CompletedCheckout done)
    {
        Assert.Equal("processed", await BillingHost.StatusOfAsync(await Host.SendAsync("checkout.session.completed", "checkout.session", session.Id, metadata: session.Metadata)));
        Assert.Equal("processed", await BillingHost.StatusOfAsync(await Host.SendAsync("invoice.paid", "invoice", done.InvoiceId)));
    }

    private Task<List<MembershipPeriod>> PeriodsAsync(Guid account) =>
        Host.WithDb(db => db.Periods.AsNoTracking().Where(p => p.AccountId == account).OrderBy(p => p.StartsAt).ToListAsync());

    private Task<List<Payment>> PaymentsAsync(Guid account) =>
        Host.WithDb(db => db.Payments.AsNoTracking().Where(p => p.AccountId == account).OrderBy(p => p.PaidAt).ToListAsync());

    private Task<Subscription> SubscriptionAsync(Guid account) =>
        Host.WithDb(db => db.Subscriptions.AsNoTracking().SingleAsync(s => s.AccountId == account));

    private async Task<MembershipState> StateAsync(Guid account)
    {
        var periods = await PeriodsAsync(account);
        var sub = await SubscriptionAsync(account);
        return MembershipStateCalculator.Calculate(
            new MembershipFacts([.. periods.Select(p => new PeriodSpan(p.StartsAt, p.EndsAt))], new SubscriptionFacts(sub.Status, sub.CancelAtPeriodEnd), null),
            DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task Bad_or_missing_signature_is_a_400_and_stores_nothing()
    {
        var json = Host.Fake.BuildEvent("evt_it_bad_" + Guid.NewGuid().ToString("N"), "invoice.paid", "invoice", "in_x");

        var wrong = await Host.PostWebhookAsync(json, signature: "t=1,v1=deadbeef");
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Equal("invalid_signature", (await ApiClient.JsonAsync(wrong)).GetProperty("code").GetString());

        using var client = Host.NewHttpClient();
        var missing = await client.PostAsync("/webhooks/stripe", new StringContent(json));
        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

        var tampered = await Host.PostWebhookAsync(json, signature: Host.Fake.SignWebhook(json + " "));
        Assert.Equal(HttpStatusCode.BadRequest, tampered.StatusCode);

        Assert.Equal(0, await Host.WithDb(db => db.StripeEvents.CountAsync(e => e.Id.StartsWith("evt_it_bad_"))));
    }

    [Fact]
    public async Task Webhook_needs_no_session_and_no_csrf_token()
    {
        // The posts of every other test already prove it (no cookie, no X-CSRF-TOKEN); this one pins the status line.
        var (_, session, _) = await PaidCheckoutAsync();
        var response = await Host.SendAsync("checkout.session.expired", "checkout.session", session.Id);
        Assert.Equal("processed", await BillingHost.StatusOfAsync(response));
    }

    [Fact]
    public async Task Join_opens_a_twelve_month_period_and_records_the_payment_with_fiscal_data()
    {
        var (account, session, done) = await PaidCheckoutAsync();
        var invoice = Host.Fake.Invoices[done.InvoiceId];

        await JoinAsync(session, done);

        var period = Assert.Single(await PeriodsAsync(account));
        Assert.Equal(invoice.PeriodStart!.Value, period.StartsAt, TimeSpan.FromMilliseconds(1));
        Assert.Equal(PeriodCalculator.EndOfPeriod(invoice.PeriodStart!.Value), period.EndsAt, TimeSpan.FromMilliseconds(1));
        Assert.Equal(BillingValues.CauseJoin, period.Cause);
        Assert.Null(period.ClosedAt);

        var payment = Assert.Single(await PaymentsAsync(account));
        Assert.Equal(period.PaymentId, payment.Id);
        Assert.Equal((10m, 0.25m, 9.75m), (payment.AmountGross, payment.StripeFee, payment.AmountNet));
        Assert.Equal((done.InvoiceId, done.ChargeId, done.BalanceTransactionId), (payment.StripeInvoiceId, payment.StripeChargeId, payment.StripeBalanceTransactionId));
        Assert.Equal("eur", payment.Currency);
        Assert.Equal("Ana García", payment.PayerName);
        Assert.Equal(BillingValues.PaymentPaid, payment.Status);
        Assert.Equal(BillingValues.SourceStripe, payment.Source);
        Assert.NotNull(payment.ReceiptUrl);

        var sub = await SubscriptionAsync(account);
        Assert.Equal((done.SubscriptionId, done.CustomerId, "active", false), (sub.StripeSubscriptionId, sub.StripeCustomerId, sub.Status, sub.CancelAtPeriodEnd));

        var member = await Host.WithDb(db => db.Members.AsNoTracking().SingleAsync(m => m.AccountId == account));
        Assert.Null(member.CheckoutSessionId);
        Assert.Equal(done.CustomerId, member.StripeCustomerId);
        Assert.Equal(("socio", "stripe"), (member.Level, member.Source));
        Assert.Equal(MadridTime.DateOf(period.StartsAt), member.HistoricalSince);

        Assert.Equal(MembershipState.Member, await StateAsync(account));
        Assert.Equal(1, await Host.OutboxCountAsync(account, "MembershipStarted"));
        Assert.Equal(0, await Host.OutboxCountAsync(account, "MembershipRenewed"));
    }

    [Fact]
    public async Task A_duplicate_event_answers_200_and_changes_nothing()
    {
        var (account, session, done) = await PaidCheckoutAsync();
        await JoinAsync(session, done);

        var eventId = "evt_it_dup_" + Guid.NewGuid().ToString("N");
        Assert.Equal("processed", await BillingHost.StatusOfAsync(await Host.SendAsync("invoice.paid", "invoice", done.InvoiceId, eventId)));
        Assert.Equal("duplicate", await BillingHost.StatusOfAsync(await Host.SendAsync("invoice.paid", "invoice", done.InvoiceId, eventId)));

        // Stripe "resend" creates a new event id for the same invoice: still no second payment or period.
        Assert.Equal("processed", await BillingHost.StatusOfAsync(await Host.SendAsync("invoice.paid", "invoice", done.InvoiceId)));

        Assert.Single(await PaymentsAsync(account));
        Assert.Single(await PeriodsAsync(account));
        Assert.Equal(1, await Host.OutboxCountAsync(account, "MembershipStarted"));
    }

    [Fact]
    public async Task Events_in_the_wrong_order_end_in_the_same_state()
    {
        var (account, session, done) = await PaidCheckoutAsync();
        await Host.Fake.CancelSubscriptionAsync(done.SubscriptionId, SubscriptionCancellation.AtPeriodEnd, Ct);

        // subscription.updated first, then invoice.paid, then checkout.session.completed.
        Assert.Equal("processed", await BillingHost.StatusOfAsync(await Host.SendAsync("customer.subscription.updated", "subscription", done.SubscriptionId, metadata: session.Metadata)));
        Assert.Empty(await PeriodsAsync(account));
        Assert.True((await SubscriptionAsync(account)).CancelAtPeriodEnd);

        Assert.Equal("processed", await BillingHost.StatusOfAsync(await Host.SendAsync("invoice.paid", "invoice", done.InvoiceId)));
        Assert.Equal("processed", await BillingHost.StatusOfAsync(await Host.SendAsync("checkout.session.completed", "checkout.session", session.Id, metadata: session.Metadata)));

        Assert.Single(await PeriodsAsync(account));
        Assert.Single(await PaymentsAsync(account));
        Assert.Single(await Host.WithDb(db => db.Subscriptions.AsNoTracking().Where(s => s.AccountId == account).ToListAsync()));
        Assert.Equal(MembershipState.ScheduledCancellation, await StateAsync(account));
    }

    [Fact]
    public async Task Renewal_adds_a_contiguous_period_and_a_second_payment()
    {
        var (account, session, done) = await PaidCheckoutAsync();
        await JoinAsync(session, done);

        var renewal = Host.Fake.Renew(done.SubscriptionId);
        Assert.Equal("processed", await BillingHost.StatusOfAsync(await Host.SendAsync("invoice.paid", "invoice", renewal.Id)));

        var periods = await PeriodsAsync(account);
        Assert.Equal(2, periods.Count);
        Assert.Equal(BillingValues.CauseRenewal, periods[1].Cause);
        Assert.True(Math.Abs((periods[1].StartsAt - periods[0].EndsAt).TotalHours) <= 1, "renewal must continue the first period");
        Assert.Equal(PeriodCalculator.EndOfPeriod(periods[1].StartsAt), periods[1].EndsAt);
        Assert.Equal(2, (await PaymentsAsync(account)).Count);
        Assert.Equal(periods[1].PaymentId, (await PaymentsAsync(account))[1].Id);
        Assert.Equal(1, await Host.OutboxCountAsync(account, "MembershipRenewed"));
        Assert.Equal(1, await Host.OutboxCountAsync(account, "MembershipStarted"));
    }

    [Fact]
    public async Task A_failed_payment_puts_the_account_in_payment_pending()
    {
        var (account, session, done) = await PaidCheckoutAsync();
        await JoinAsync(session, done);

        var failed = Host.Fake.FailPayment(done.SubscriptionId);
        Assert.Equal("processed", await BillingHost.StatusOfAsync(await Host.SendAsync("invoice.payment_failed", "invoice", failed.Id)));

        var sub = await SubscriptionAsync(account);
        Assert.Equal("past_due", sub.Status);
        Assert.NotNull(sub.LastPaymentFailedAt);
        Assert.Equal(MembershipState.PaymentPending, await StateAsync(account));
        Assert.Single(await PeriodsAsync(account));

        // Stripe collects it on a retry: back to member.
        var renewal = Host.Fake.Renew(done.SubscriptionId);
        await Host.SendAsync("invoice.paid", "invoice", renewal.Id);
        sub = await SubscriptionAsync(account);
        Assert.Equal(("active", null), (sub.Status, sub.LastPaymentFailedAt));
        Assert.Equal(MembershipState.Member, await StateAsync(account));
    }

    [Fact]
    public async Task Cancel_at_period_end_toggles_between_scheduled_cancellation_and_member()
    {
        var (account, session, done) = await PaidCheckoutAsync();
        await JoinAsync(session, done);

        await Host.Fake.CancelSubscriptionAsync(done.SubscriptionId, SubscriptionCancellation.AtPeriodEnd, Ct);
        await Host.SendAsync("customer.subscription.updated", "subscription", done.SubscriptionId, metadata: session.Metadata);
        Assert.True((await SubscriptionAsync(account)).CancelAtPeriodEnd);
        Assert.Equal(MembershipState.ScheduledCancellation, await StateAsync(account));

        Host.Fake.Reactivate(done.SubscriptionId);
        await Host.SendAsync("customer.subscription.updated", "subscription", done.SubscriptionId, metadata: session.Metadata);
        Assert.False((await SubscriptionAsync(account)).CancelAtPeriodEnd);
        Assert.Equal(MembershipState.Member, await StateAsync(account));
    }

    [Fact]
    public async Task Subscription_deleted_marks_it_ended_but_keeps_the_paid_period_open()
    {
        var (account, session, done) = await PaidCheckoutAsync();
        await JoinAsync(session, done);

        await Host.Fake.CancelSubscriptionAsync(done.SubscriptionId, SubscriptionCancellation.Immediately, Ct);
        Assert.Equal("processed", await BillingHost.StatusOfAsync(await Host.SendAsync("customer.subscription.deleted", "subscription", done.SubscriptionId, metadata: session.Metadata)));

        var sub = await SubscriptionAsync(account);
        Assert.Equal("canceled", sub.Status);
        Assert.NotNull(sub.EndedAt);
        var period = Assert.Single(await PeriodsAsync(account));
        Assert.Null(period.ClosedAt); // closed at its original end by membership-expire, never by the webhook
        Assert.Equal(MembershipState.ScheduledCancellation, await StateAsync(account));
    }

    [Fact]
    public async Task A_refund_updates_the_payment_but_does_not_end_the_membership()
    {
        var (account, session, done) = await PaidCheckoutAsync();
        await JoinAsync(session, done);

        Host.Fake.Refund(done.ChargeId, 400);
        await Host.SendAsync("charge.refunded", "charge", done.ChargeId);
        var payment = Assert.Single(await PaymentsAsync(account));
        Assert.Equal((4m, BillingValues.PaymentPartiallyRefunded), (payment.RefundedAmount, payment.Status));
        Assert.NotNull(payment.RefundedAt);

        Host.Fake.Refund(done.ChargeId, 600);
        await Host.SendAsync("charge.refunded", "charge", done.ChargeId);
        payment = Assert.Single(await PaymentsAsync(account));
        Assert.Equal((10m, BillingValues.PaymentRefunded), (payment.RefundedAmount, payment.Status));

        Assert.Equal(MembershipState.Member, await StateAsync(account));
        Assert.Null((await PeriodsAsync(account)).Single().ClosedAt);
    }

    [Fact]
    public async Task A_refund_does_not_touch_fee_or_net()
    {
        var (account, session, done) = await PaidCheckoutAsync();
        await JoinAsync(session, done);

        Host.Fake.Refund(done.ChargeId, 1000);
        await Host.SendAsync("charge.refunded", "charge", done.ChargeId);

        var payment = Assert.Single(await PaymentsAsync(account));
        Assert.Equal((10m, 0.25m, 9.75m, BillingValues.PaymentRefunded), (payment.AmountGross, payment.StripeFee, payment.AmountNet, payment.Status));
    }

    [Fact]
    public async Task A_refund_that_arrives_before_the_invoice_is_picked_up_when_the_invoice_is_processed()
    {
        var (account, session, done) = await PaidCheckoutAsync();
        Host.Fake.Refund(done.ChargeId, 400);
        Assert.Equal("ignored", await BillingHost.StatusOfAsync(await Host.SendAsync("charge.refunded", "charge", done.ChargeId)));

        await JoinAsync(session, done);

        var payment = Assert.Single(await PaymentsAsync(account));
        Assert.Equal((4m, BillingValues.PaymentPartiallyRefunded), (payment.RefundedAmount, payment.Status));
    }

    [Fact]
    public async Task Payer_nif_and_foreign_currency_settlement_are_stored_as_reported()
    {
        var (account, session, done) = await PaidCheckoutAsync();
        Host.Fake.SetInvoice(Host.Fake.Invoices[done.InvoiceId] with { CustomerTaxIds = [new StripeTaxId("es_cif", "12345678z")] });
        Host.Fake.SetBalanceTransaction(new StripeBalanceTransaction(done.BalanceTransactionId, 1000, 40, 960, "usd", DateTimeOffset.UtcNow));
        await JoinAsync(session, done);

        var payment = Assert.Single(await PaymentsAsync(account));
        Assert.Equal("12345678Z", payment.PayerNif);
        Assert.Equal(("eur", 0.40m, 9.60m), (payment.Currency, payment.StripeFee, payment.AmountNet));
    }

    [Fact]
    public async Task A_refund_of_a_charge_we_never_recorded_is_ignored()
    {
        Assert.Equal("ignored", await BillingHost.StatusOfAsync(await Host.SendAsync("charge.refunded", "charge", "ch_unknown_" + Guid.NewGuid().ToString("N"))));
    }

    [Fact]
    public async Task An_unknown_account_is_recorded_and_ignored_with_a_note()
    {
        var stranger = Guid.NewGuid();
        var session = await Host.StartCheckoutAsync(stranger, storeOnMember: false);
        var done = Host.Fake.CompleteCheckout(session.Id);

        var eventId = "evt_it_unknown_" + Guid.NewGuid().ToString("N");
        Assert.Equal("unknown_account", await BillingHost.StatusOfAsync(await Host.SendAsync("invoice.paid", "invoice", done.InvoiceId, eventId)));

        Assert.Empty(await PaymentsAsync(stranger));
        Assert.Empty(await PeriodsAsync(stranger));
        var row = await Host.WithDb(db => db.StripeEvents.AsNoTracking().SingleAsync(e => e.Id == eventId));
        Assert.NotNull(row.ProcessedAt);
        Assert.Equal("unknown_account", row.Error);
    }

    [Fact]
    public async Task Events_of_another_kind_are_stored_and_ignored()
    {
        var account = await Host.NewAccountAsync();
        var session = await Host.StartCheckoutAsync(account, kind: "donation", storeOnMember: false);
        var done = Host.Fake.CompleteCheckout(session.Id);

        // The kind travels on the event object...
        var byEvent = "evt_it_kind_" + Guid.NewGuid().ToString("N");
        Assert.Equal("ignored", await BillingHost.StatusOfAsync(await Host.SendAsync("checkout.session.completed", "checkout.session", session.Id, byEvent, session.Metadata)));
        // ...or only on the subscription behind an invoice.
        Assert.Equal("ignored", await BillingHost.StatusOfAsync(await Host.SendAsync("invoice.paid", "invoice", done.InvoiceId)));
        Assert.Equal("ignored", await BillingHost.StatusOfAsync(await Host.SendAsync("customer.created", "customer", "cus_x")));

        Assert.Empty(await PaymentsAsync(account));
        Assert.Empty(await PeriodsAsync(account));
        Assert.NotNull((await Host.WithDb(db => db.StripeEvents.AsNoTracking().SingleAsync(e => e.Id == byEvent))).ProcessedAt);
    }

    [Fact]
    public async Task A_failed_processing_answers_500_and_the_retry_of_the_same_event_succeeds()
    {
        var (account, session, done) = await PaidCheckoutAsync();
        await Host.SendAsync("checkout.session.completed", "checkout.session", session.Id, metadata: session.Metadata);

        var eventId = "evt_it_retry_" + Guid.NewGuid().ToString("N");
        var json = Host.Fake.BuildEvent(eventId, "invoice.paid", "invoice", done.InvoiceId);
        Host.Fake.FailWith = new StripeGatewayException("Stripe is down", httpStatus: 503);
        try
        {
            var failed = await Host.PostWebhookAsync(json);
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
            Assert.Equal("processing_failed", (await ApiClient.JsonAsync(failed)).GetProperty("code").GetString());
        }
        finally
        {
            Host.Fake.FailWith = null;
        }

        var row = await Host.WithDb(db => db.StripeEvents.AsNoTracking().SingleAsync(e => e.Id == eventId));
        Assert.Null(row.ProcessedAt);
        Assert.Contains("Stripe is down", row.Error, StringComparison.Ordinal);
        Assert.Empty(await PeriodsAsync(account));
        Assert.Empty(await PaymentsAsync(account));

        // Stripe retries the same event id: it exists but is not processed, so it is processed now.
        Assert.Equal("processed", await BillingHost.StatusOfAsync(await Host.PostWebhookAsync(json)));
        Assert.Single(await PeriodsAsync(account));
        row = await Host.WithDb(db => db.StripeEvents.AsNoTracking().SingleAsync(e => e.Id == eventId));
        Assert.NotNull(row.ProcessedAt);
        Assert.Null(row.Error);

        // And from now on it is a replay.
        Assert.Equal("duplicate", await BillingHost.StatusOfAsync(await Host.PostWebhookAsync(json)));
    }

    [Fact]
    public async Task A_failure_in_the_middle_leaves_no_partial_changes()
    {
        var (account, session, done) = await PaidCheckoutAsync();
        // The charge cannot be read: the subscription row, payment and period of this event must all roll back together.
        Host.Fake.SetCharge(Host.Fake.Charges[done.ChargeId] with { BalanceTransactionId = "txn_missing" });

        var response = await Host.SendAsync("invoice.paid", "invoice", done.InvoiceId);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Empty(await PaymentsAsync(account));
        Assert.Empty(await PeriodsAsync(account));
        Assert.Empty(await Host.WithDb(db => db.Subscriptions.AsNoTracking().Where(s => s.AccountId == account).ToListAsync()));
    }
}
