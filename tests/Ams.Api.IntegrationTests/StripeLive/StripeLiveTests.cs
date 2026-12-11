using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.Stripe;
using Xunit.Abstractions;

namespace Ams.Api.IntegrationTests.StripeLive;

/// <summary>
/// M3.10 / M6.2: the membership billing against the real Stripe test mode with test clocks (renewal, failure, cancellation,
/// reactivation, refund, duplicate and out-of-order events). Never runs in CI. Results: <c>docs/technical/stripe.md</c>.
/// </summary>
[Trait("Category", "StripeLive")]
[Collection(ApiTestGroup.Name)]
public sealed class StripeLiveTests(ApiFixture fixture, ITestOutputHelper output)
{
    private static async Task<StripeLiveHost> JoinedAsync(ApiFixture fixture, params (string Key, string Value)[] extra)
    {
        var host = await StripeLiveHost.StartAsync(fixture);
        try
        {
            await host.SubscribeAsync(extra);
            await host.DeliverAsync("invoice.paid");
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>Stripe finalises and charges a renewal invoice about one hour after the period ends.</summary>
    private static DateTimeOffset AfterRenewal(StripeLiveHost host, int years = 1) => host.Clock.Start.AddYears(years).AddHours(3);

    private static async Task ReversedAsync(StripeLiveHost host)
    {
        foreach (var (_, json) in (await host.NewEventsAsync("invoice.paid")).AsEnumerable().Reverse())
        {
            await host.PostAsync(json);
        }
    }

    [StripeLiveFact]
    public async Task Join_records_the_payment_with_the_real_fee_and_a_twelve_month_period()
    {
        await using var host = await JoinedAsync(fixture);

        var payment = Assert.Single(await host.PaymentsAsync());
        output.WriteLine($"gross={payment.AmountGross} fee={payment.StripeFee} net={payment.AmountNet} txn={payment.StripeBalanceTransactionId is not null}");
        Assert.Equal(10m, payment.AmountGross);
        Assert.Equal("eur", payment.Currency);
        Assert.NotNull(payment.StripeChargeId);
        Assert.NotNull(payment.StripeBalanceTransactionId);
        Assert.True(payment.StripeFee > 0, "the Stripe fee was not recorded");
        Assert.Equal(payment.AmountGross - payment.StripeFee, payment.AmountNet);

        var period = Assert.Single(await host.PeriodsAsync());
        Assert.Equal(PeriodCalculator.EndOfPeriod(period.StartsAt), period.EndsAt);
        var sub = await host.SubscriptionAsync();
        Assert.Equal("active", sub.Status);
        Assert.Equal(period.EndsAt, sub.CurrentPeriodEnd!.Value, TimeSpan.FromMinutes(1));
        Assert.Contains("membership/welcome", host.MailTemplates());
    }

    [StripeLiveFact]
    public async Task Renewal_adds_one_contiguous_year_and_replayed_events_change_nothing()
    {
        await using var host = await JoinedAsync(fixture);
        await host.AdvanceToAsync(AfterRenewal(host));
        await host.DeliverAsync("invoice.paid");

        var periods = await host.PeriodsAsync();
        Assert.Equal(2, periods.Count);
        Assert.Equal(periods[0].EndsAt, periods[1].StartsAt, TimeSpan.FromMinutes(1));
        Assert.Equal(BillingValues.CauseRenewal, periods[1].Cause);
        Assert.Equal(2, (await host.PaymentsAsync()).Count);
        var mails = host.MailTemplates().Count;

        // The same events again, newest first: all duplicates.
        foreach (var json in host.Posted.AsEnumerable().Reverse().ToList())
        {
            Assert.Equal("duplicate", await host.PostAsync(json));
        }

        Assert.Equal(2, (await host.PeriodsAsync()).Count);
        Assert.Equal(2, (await host.PaymentsAsync()).Count);
        Assert.Equal(mails, host.MailTemplates().Count);
    }

    [StripeLiveFact]
    public async Task Events_delivered_newest_first_give_the_same_result()
    {
        await using var host = await StripeLiveHost.StartAsync(fixture);
        await host.SubscribeAsync();
        await ReversedAsync(host);
        await host.AdvanceToAsync(AfterRenewal(host));
        await ReversedAsync(host); // e.g. customer.subscription.updated before or after invoice.paid

        var payments = await host.PaymentsAsync();
        Assert.Equal(2, payments.Count);
        var periods = await host.PeriodsAsync();
        foreach (var p in periods)
        {
            output.WriteLine($"{p.StartsAt:u} -> {p.EndsAt:u} {p.Cause}");
        }

        Assert.Equal(2, periods.Count);
        Assert.Equal(host.Clock.Start, periods[0].StartsAt, TimeSpan.FromMinutes(5));
        Assert.Equal(periods[0].EndsAt, periods[1].StartsAt, TimeSpan.FromMinutes(1));
    }

    [StripeLiveFact]
    public async Task A_failed_renewal_is_flagged_and_recovers_when_the_card_is_replaced()
    {
        await using var host = await JoinedAsync(fixture);
        await host.SetCardAsync("pm_card_chargeCustomerFail"); // 4000 0000 0000 0341
        await host.AdvanceToAsync(AfterRenewal(host));
        await host.DeliverAsync("invoice.payment_failed");

        var failed = await host.SubscriptionAsync();
        Assert.Equal("past_due", failed.Status);
        Assert.NotNull(failed.LastPaymentFailedAt);
        Assert.Single(await host.PeriodsAsync());
        Assert.Single(host.MailTemplates(), t => t == "membership/payment-failed");

        await host.SetCardAsync("pm_card_visa");
        var invoice = (await host.Stripe.GetAsync("subscriptions/" + host.SubscriptionId)).GetProperty("latest_invoice").GetString();
        await host.Stripe.PostAsync($"invoices/{invoice}/pay");
        await host.DeliverAsync("invoice.paid");

        var recovered = await host.SubscriptionAsync();
        Assert.Equal("active", recovered.Status);
        Assert.Null(recovered.LastPaymentFailedAt);
        Assert.Equal(2, (await host.PeriodsAsync()).Count);
    }

    [StripeLiveFact]
    public async Task A_renewal_that_keeps_failing_ends_the_membership()
    {
        await using var host = await JoinedAsync(fixture);
        await host.SetCardAsync("pm_card_chargeCustomerFail");
        await host.AdvanceToAsync(AfterRenewal(host));

        // Two weeks of failed charges: still a member (payment pending), and the nightly job does not close the period.
        await host.AdvanceToAsync(host.Clock.Start.AddYears(1).AddDays(14));
        await host.DeliverAsync("invoice.payment_failed");
        await host.RunExpiryJobAsync();
        Assert.Equal("past_due", (await host.SubscriptionAsync()).Status);
        Assert.Null(Assert.Single(await host.PeriodsAsync()).ClosedAt);
        Assert.True(await host.IsMemberAsync());

        await host.AdvanceToAsync(host.Clock.Start.AddYears(1).AddDays(35)); // past every retry the dashboard can configure (4 weeks by default)
        await host.DeliverAsync("customer.subscription.deleted");

        var sub = await host.SubscriptionAsync();
        Assert.False(await host.IsMemberAsync());
        output.WriteLine($"final status after the retries: {sub.Status}, ended={sub.EndedAt:u}");
        Assert.True(sub.Status is "canceled" or "unpaid", sub.Status); // past_due here = the dashboard keeps it alive: fix the setting
        Assert.Single(host.MailTemplates(), t => t == "membership/payment-failed");

        await host.RunExpiryJobAsync();
        Assert.NotNull(Assert.Single(await host.PeriodsAsync()).ClosedAt);
    }

    [StripeLiveFact]
    public async Task A_scheduled_cancellation_keeps_the_year_and_then_ends_it()
    {
        await using var host = await JoinedAsync(fixture);
        await host.WithGateway(g => g.CancelSubscriptionAsync(host.SubscriptionId, SubscriptionCancellation.AtPeriodEnd, default));
        await host.DeliverAsync("customer.subscription.updated");

        Assert.True((await host.SubscriptionAsync()).CancelAtPeriodEnd);
        Assert.Contains("membership/cancellation-scheduled", host.MailTemplates());
        Assert.Null(Assert.Single(await host.PeriodsAsync()).ClosedAt);

        await host.AdvanceToAsync(AfterRenewal(host));
        await host.DeliverAsync("customer.subscription.deleted");
        await host.RunExpiryJobAsync();

        var sub = await host.SubscriptionAsync();
        Assert.Equal("canceled", sub.Status);
        Assert.NotNull(sub.EndedAt);
        var period = Assert.Single(await host.PeriodsAsync());
        Assert.NotNull(period.ClosedAt);
        Assert.Equal("cancelled", period.EndCause);
        Assert.Single(await host.PaymentsAsync());
    }

    [StripeLiveFact]
    public async Task A_cancelled_subscription_can_be_reactivated_before_the_end()
    {
        await using var host = await JoinedAsync(fixture);
        await host.WithGateway(g => g.CancelSubscriptionAsync(host.SubscriptionId, SubscriptionCancellation.AtPeriodEnd, default));
        await host.DeliverAsync("customer.subscription.updated");
        await host.WithGateway(g => g.ResumeSubscriptionAsync(host.SubscriptionId, default));
        await host.DeliverAsync("customer.subscription.updated");

        Assert.False((await host.SubscriptionAsync()).CancelAtPeriodEnd);
        Assert.Contains("membership/reactivated", host.MailTemplates());

        await host.AdvanceToAsync(AfterRenewal(host));
        await host.DeliverAsync("invoice.paid");
        Assert.Equal(2, (await host.PeriodsAsync()).Count);
    }

    /// <summary>
    /// With flexible billing the Customer Portal schedules the cancellation with a date (<c>cancel_at</c>) and leaves
    /// <c>cancel_at_period_end</c> false: it must count as a scheduled cancellation too.
    /// </summary>
    [StripeLiveFact]
    public async Task A_cancellation_scheduled_by_date_counts_as_scheduled_and_can_be_undone()
    {
        await using var host = await JoinedAsync(fixture, ("billing_mode[type]", "flexible"));
        var changed = await host.Stripe.PostAsync("subscriptions/" + host.SubscriptionId, ("cancel_at", "min_period_end"));
        output.WriteLine($"cancel_at={changed.GetProperty("cancel_at")} cancel_at_period_end={changed.GetProperty("cancel_at_period_end")}");
        await host.DeliverAsync("customer.subscription.updated");
        Assert.True((await host.SubscriptionAsync()).CancelAtPeriodEnd);
        Assert.Contains("membership/cancellation-scheduled", host.MailTemplates());

        await host.WithGateway(g => g.ResumeSubscriptionAsync(host.SubscriptionId, default));
        await host.DeliverAsync("customer.subscription.updated");
        Assert.False((await host.SubscriptionAsync()).CancelAtPeriodEnd);
        var remote = await host.Stripe.GetAsync("subscriptions/" + host.SubscriptionId);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, remote.GetProperty("cancel_at").ValueKind);

        // Scheduled again and left to end: the membership closes and no second "reactivated" mail goes out.
        await host.Stripe.PostAsync("subscriptions/" + host.SubscriptionId, ("cancel_at", "min_period_end"));
        await host.DeliverAsync("customer.subscription.updated");
        await host.AdvanceToAsync(AfterRenewal(host));
        await host.DeliverAsync("customer.subscription.deleted");
        await host.RunExpiryJobAsync();
        Assert.Equal("canceled", (await host.SubscriptionAsync()).Status);
        Assert.Equal("cancelled", Assert.Single(await host.PeriodsAsync()).EndCause);
        Assert.Single(host.MailTemplates(), m => m == "membership/reactivated");
    }

    [StripeLiveFact]
    public async Task A_refund_is_recorded_and_does_not_end_the_membership()
    {
        await using var host = await JoinedAsync(fixture);
        var charge = Assert.Single(await host.PaymentsAsync()).StripeChargeId!;
        await host.Stripe.PostAsync("refunds", ("charge", charge));
        await host.DeliverAsync("charge.refunded");

        Assert.Equal(10m, Assert.Single(await host.PaymentsAsync()).RefundedAmount);
        Assert.Null(Assert.Single(await host.PeriodsAsync()).ClosedAt);
    }

    [StripeLiveFact]
    public async Task Our_checkout_session_and_portal_session_are_accepted_by_stripe()
    {
        await using var host = await StripeLiveHost.StartAsync(fixture);
        var metadata = new Dictionary<string, string> { ["kind"] = "membership", ["account_id"] = host.AccountId.ToString() };
        var session = await host.WithGateway(g => g.CreateSubscriptionCheckoutAsync(
            new CreateCheckoutSessionRequest(
                host.CustomerId, null, host.AccountId.ToString(), metadata,
                "https://localhost/hazte-socio/gracias?session_id={CHECKOUT_SESSION_ID}", "https://localhost/hazte-socio?step=pago"),
            default));
        Assert.StartsWith("https://checkout.stripe.com/", session.Url, StringComparison.Ordinal);

        var raw = await host.Stripe.GetAsync($"checkout/sessions/{session.Id}");
        Assert.Equal("subscription", raw.GetProperty("mode").GetString());
        Assert.Equal(1000, raw.GetProperty("amount_total").GetInt64());
        Assert.Equal("card", Assert.Single(raw.GetProperty("payment_method_types").EnumerateArray()).GetString());

        await host.Stripe.PostAsync($"checkout/sessions/{session.Id}/expire");
        await host.DeliverAsync("checkout.session.expired");

        var portal = await host.WithGateway(g => g.CreatePortalSessionAsync(host.CustomerId, default));
        Assert.StartsWith("https://billing.stripe.com/", portal.Url, StringComparison.Ordinal);
    }

    /// <summary>Writes real (then hand-sanitised) responses for <c>tests/Ams.Stripe.Tests/Fixtures</c> when <c>STRIPE_FIXTURES_DIR</c> is set.</summary>
    [StripeLiveFact]
    public async Task Capture_the_mapping_fixtures()
    {
        if (Environment.GetEnvironmentVariable("STRIPE_FIXTURES_DIR") is not { Length: > 0 } directory)
        {
            return;
        }

        await using var host = await JoinedAsync(fixture);
        await host.WithGateway(g => g.CancelSubscriptionAsync(host.SubscriptionId, SubscriptionCancellation.AtPeriodEnd, default));
        var subscription = await host.Stripe.GetAsync("subscriptions/" + host.SubscriptionId);
        var invoice = await host.Stripe.GetAsync($"invoices/{subscription.GetProperty("latest_invoice").GetString()}?expand[]=payments");
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "subscription.raw.json"), subscription.GetRawText());
        await File.WriteAllTextAsync(Path.Combine(directory, "invoice.raw.json"), invoice.GetRawText());
    }
}
