using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Identity.Contracts;
using Ams.Membership.Billing;
using Ams.Membership.Contracts;
using Ams.Membership.Infrastructure;
using Ams.Messaging.Contracts;
using Ams.Stripe;
using Ams.Stripe.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests.Membership;

/// <summary>
/// M3.9: the membership e-mails queued by the webhook, the expiry job and the <c>reminders</c> job, observed through a
/// recording <see cref="IEmailService"/> (templates, recipients, deduplication keys, idempotent re-runs).
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class NotificationTests(ApiFixture fixture)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private BillingHost Host => BillingHost.Plain(fixture);

    private static CancellationToken Ct => CancellationToken.None;

    private async Task<string> EmailOfAsync(Guid account)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        var contact = await scope.ServiceProvider.GetRequiredService<IIdentityApi>().GetContactAsync(account, Ct);
        return contact!.Email!;
    }

    private async Task JoinAsync(Guid account)
    {
        var session = await Host.StartCheckoutAsync(account);
        var done = Host.Fake.CompleteCheckout(session.Id, "Ana García");
        await BillingHost.StatusOfAsync(await Host.SendAsync("checkout.session.completed", "checkout.session", session.Id, metadata: session.Metadata));
        await BillingHost.StatusOfAsync(await Host.SendAsync("invoice.paid", "invoice", done.InvoiceId));
        Joined = done;
    }

    private CompletedCheckout? Joined { get; set; }

    private async Task<int> RunAsync(Func<IMembershipJobs, Task<int>> job)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        return await job(scope.ServiceProvider.GetRequiredService<IMembershipJobs>());
    }

    private Task<int> RunRemindersAsync() => RunAsync(j => j.SendRemindersAsync(Ct));

    private async Task MakeMinorWithGuardianAsync(Guid account, string guardianEmail, int age)
    {
        await using (var scope = Host.Services.CreateAsyncScope())
        {
            var birth = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-age).AddDays(-30);
            Assert.Equal(SetBirthDateOutcome.Set, await scope.ServiceProvider.GetRequiredService<IIdentityApi>().SetBirthDateAsync(account, birth, Ct));
        }

        await Host.WithDb(async db =>
        {
            var member = await db.Members.FirstOrDefaultAsync(m => m.AccountId == account);
            if (member is null)
            {
                member = new Member { AccountId = account, CreatedAt = Now, UpdatedAt = Now };
                db.Members.Add(member);
            }

            member.GuardianName = "Marta Tutora";
            member.GuardianEmail = guardianEmail;
            await db.SaveChangesAsync();
            return 0;
        });
    }

    private async Task<MembershipPeriod> AddPeriodAsync(Guid account, DateTimeOffset start, DateTimeOffset end)
    {
        var period = new MembershipPeriod { Id = Guid.CreateVersion7(), AccountId = account, StartsAt = start, EndsAt = end, Cause = BillingValues.CauseJoin, CreatedAt = start };
        await Host.WithDb(async db =>
        {
            db.Periods.Add(period);
            await db.SaveChangesAsync();
            return 0;
        });
        return period;
    }

    private Task<int> AddSubscriptionAsync(Guid account, string status, bool cancelAtPeriodEnd) =>
        Host.WithDb(async db =>
        {
            db.Subscriptions.Add(new Subscription
            {
                Id = Guid.CreateVersion7(),
                AccountId = account,
                StripeCustomerId = "cus_x",
                StripeSubscriptionId = "sub_it_" + Guid.NewGuid().ToString("N")[..12],
                Status = status,
                CancelAtPeriodEnd = cancelAtPeriodEnd,
                CreatedAt = Now,
                UpdatedAt = Now,
            });
            await db.SaveChangesAsync();
            return 0;
        });

    // ---- webhook ----

    [Fact]
    public async Task Join_queues_one_welcome_mail_for_the_member_with_the_confirmation_link()
    {
        var account = await Host.NewAccountAsync();
        await JoinAsync(account);

        var mail = Assert.Single(Host.Mails.For(account));
        Assert.Equal("membership/welcome", mail.Template);
        Assert.Equal([await EmailOfAsync(account)], mail.To);
        Assert.Equal($"welcome:{Joined!.InvoiceId}", mail.DeduplicationKey);
        Assert.Equal("membership", mail.Category);
        Assert.Equal("10,00 €", mail.Model["amount"]);
        Assert.Equal(true, mail.Model["has_confirm_link"]); // the e-mail is still unconfirmed
        Assert.StartsWith("https://", (string)mail.Model["confirm_email_url"]!, StringComparison.Ordinal);

        // A second event for the same invoice changes nothing and sends nothing.
        await Host.SendAsync("invoice.paid", "invoice", Joined.InvoiceId);
        Assert.Single(Host.Mails.For(account));
    }

    [Fact]
    public async Task Renewal_failure_and_cancellation_toggles_queue_their_mails()
    {
        var account = await Host.NewAccountAsync();
        await JoinAsync(account);
        var done = Joined!;

        var renewal = Host.Fake.Renew(done.SubscriptionId);
        await Host.SendAsync("invoice.paid", "invoice", renewal.Id);
        var receipt = Assert.Single(Host.Mails.For(account), m => m.Template == "membership/renewal-receipt");
        Assert.Equal($"renewal-receipt:{renewal.Id}", receipt.DeduplicationKey);

        var failed = Host.Fake.FailPayment(done.SubscriptionId);
        await Host.SendAsync("invoice.payment_failed", "invoice", failed.Id);
        await Host.SendAsync("invoice.payment_failed", "invoice", failed.Id, eventId: "evt_it_again_" + Guid.NewGuid().ToString("N"));
        var failure = Assert.Single(Host.Mails.For(account), m => m.Template == "membership/payment-failed");
        Assert.Equal($"payment-failed:{failed.Id}", failure.DeduplicationKey);

        var metadata = BillingHost.MembershipMetadata(account);
        await Host.Fake.CancelSubscriptionAsync(done.SubscriptionId, SubscriptionCancellation.AtPeriodEnd, Ct);
        await Host.SendAsync("customer.subscription.updated", "subscription", done.SubscriptionId, metadata: metadata);
        var scheduled = Assert.Single(Host.Mails.For(account), m => m.Template == "membership/cancellation-scheduled");
        Assert.Equal(true, scheduled.Model["has_end_date"]);

        Host.Fake.Reactivate(done.SubscriptionId);
        await Host.SendAsync("customer.subscription.updated", "subscription", done.SubscriptionId, metadata: metadata);
        Assert.Single(Host.Mails.For(account), m => m.Template == "membership/reactivated");
    }

    [Fact]
    public async Task A_minor_s_mails_go_to_the_guardian_and_from_14_also_to_the_member()
    {
        var young = await Host.NewAccountAsync();
        await MakeMinorWithGuardianAsync(young, "tutora.joven@example.test", age: 10);
        await JoinAsync(young);
        var youngMail = Assert.Single(Host.Mails.For(young));
        Assert.Equal(["tutora.joven@example.test"], youngMail.To);
        Assert.Equal(true, youngMail.Model["is_minor"]);
        Assert.Equal(false, youngMail.Model["has_confirm_link"]);

        var teen = await Host.NewAccountAsync();
        await MakeMinorWithGuardianAsync(teen, "tutora.adolescente@example.test", age: 15);
        await JoinAsync(teen);
        var teenMail = Assert.Single(Host.Mails.For(teen));
        Assert.Equal(["tutora.adolescente@example.test", await EmailOfAsync(teen)], teenMail.To);
    }

    // ---- expiry job ----

    [Fact]
    public async Task Expiry_queues_one_ended_mail_per_period_and_reruns_add_none()
    {
        var account = await Host.NewAccountAsync();
        var period = await AddPeriodAsync(account, Now.AddYears(-1).AddDays(-10), Now.AddDays(-10));
        await AddSubscriptionAsync(account, "canceled", cancelAtPeriodEnd: false);

        await RunAsync(j => j.ExpirePeriodsAsync(Ct));
        await RunAsync(j => j.ExpirePeriodsAsync(Ct));

        var mail = Assert.Single(Host.Mails.For(account));
        Assert.Equal("membership/ended", mail.Template);
        Assert.Equal($"ended:{period.Id}", mail.DeduplicationKey);
    }

    // ---- reminders job ----

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Renewal_notice_is_sent_once_with_the_variant_of_the_subscription(bool cancelAtPeriodEnd, bool expectedAutoCharge)
    {
        var account = await Host.NewAccountAsync();
        var period = await AddPeriodAsync(account, Now.AddDays(-345), Now.AddDays(20));
        await AddSubscriptionAsync(account, "active", cancelAtPeriodEnd);

        await RunRemindersAsync();
        await RunRemindersAsync();

        var mail = Assert.Single(Host.Mails.For(account));
        Assert.Equal("membership/renewal-notice", mail.Template);
        Assert.Equal($"renewal-notice:{period.Id}", mail.DeduplicationKey);
        Assert.Equal(expectedAutoCharge, mail.Model["auto_charge"]);
        var stored = await Host.WithDb(db => db.Periods.AsNoTracking().SingleAsync(p => p.Id == period.Id));
        Assert.NotNull(stored.RenewalReminderSentAt);
    }

    [Fact]
    public async Task Renewal_notice_is_not_sent_when_the_period_ends_in_more_than_30_days()
    {
        var account = await Host.NewAccountAsync();
        await AddPeriodAsync(account, Now.AddDays(-200), Now.AddDays(165));
        await AddSubscriptionAsync(account, "active", cancelAtPeriodEnd: false);

        await RunRemindersAsync();

        Assert.Empty(Host.Mails.For(account));
    }

    [Fact]
    public async Task Abandoned_checkout_gets_the_24_hour_mail_then_the_7_day_one_and_never_twice()
    {
        var account = await Host.NewAccountAsync();
        var session = await Host.StartCheckoutAsync(account);
        await SetCheckoutStartedAsync(account, Now.AddHours(-25));

        await RunRemindersAsync();
        await RunRemindersAsync();
        var first = Assert.Single(Host.Mails.For(account));
        Assert.Equal("membership/abandoned-checkout", first.Template);
        Assert.Equal($"abandoned-24h:{session.Id}", first.DeduplicationKey);
        Assert.Equal(false, first.Model["after_7_days"]);

        await SetCheckoutStartedAsync(account, Now.AddDays(-8));
        await RunRemindersAsync();
        await RunRemindersAsync();
        Assert.Equal(2, Host.Mails.For(account).Count);
        Assert.Equal($"abandoned-7d:{session.Id}", Host.Mails.For(account)[1].DeduplicationKey);
    }

    [Fact]
    public async Task Abandoned_checkout_is_skipped_when_the_session_is_already_complete()
    {
        var account = await Host.NewAccountAsync();
        var session = await Host.StartCheckoutAsync(account);
        Host.Fake.CompleteCheckout(session.Id);
        await SetCheckoutStartedAsync(account, Now.AddHours(-30));

        await RunRemindersAsync();

        Assert.Empty(Host.Mails.For(account));
    }

    private Task<int> SetCheckoutStartedAsync(Guid account, DateTimeOffset startedAt) =>
        Host.WithDb(db => db.Members.Where(m => m.AccountId == account).ExecuteUpdateAsync(s => s.SetProperty(m => m.CheckoutStartedAt, startedAt)));

    [Fact]
    public async Task Adult_payer_notice_goes_to_the_member_once_while_the_customer_still_has_the_guardian_email()
    {
        var account = await Host.NewAccountAsync();
        await using (var scope = Host.Services.CreateAsyncScope())
        {
            var birth = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-18).AddDays(-2);
            await scope.ServiceProvider.GetRequiredService<IIdentityApi>().SetBirthDateAsync(account, birth, Ct);
        }

        var customerId = await Host.Fake.CreateCustomerAsync(new CreateCustomerRequest("tutora@example.test", "Marta Tutora", new Dictionary<string, string>()), Ct);
        await SetPayerAsync(account, customerId, guardianEmail: "tutora@example.test");

        await RunRemindersAsync();
        await RunRemindersAsync();

        var mail = Assert.Single(Host.Mails.For(account));
        Assert.Equal("membership/adult-payer-notice", mail.Template);
        Assert.Equal([await EmailOfAsync(account)], mail.To);
        Assert.Equal($"adult-payer:{account}", mail.DeduplicationKey);
    }

    [Fact]
    public async Task Adult_payer_notice_is_skipped_and_the_flag_cleared_once_the_customer_email_changed()
    {
        var account = await Host.NewAccountAsync();
        await using (var scope = Host.Services.CreateAsyncScope())
        {
            var birth = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-18).AddDays(-1);
            await scope.ServiceProvider.GetRequiredService<IIdentityApi>().SetBirthDateAsync(account, birth, Ct);
        }

        var customerId = await Host.Fake.CreateCustomerAsync(new CreateCustomerRequest("tutora2@example.test", null, new Dictionary<string, string>()), Ct);
        await SetPayerAsync(account, customerId, guardianEmail: "tutora2@example.test");
        Host.Fake.SetCustomerEmail(customerId, await EmailOfAsync(account));

        await RunRemindersAsync();

        Assert.Empty(Host.Mails.For(account));
        Assert.False(await Host.WithDb(db => db.Members.Where(m => m.AccountId == account).Select(m => m.CustomerInGuardianName).SingleAsync()));
    }

    private Task<int> SetPayerAsync(Guid account, string customerId, string guardianEmail) =>
        Host.WithDb(async db =>
        {
            var member = await db.Members.FirstOrDefaultAsync(m => m.AccountId == account);
            if (member is null)
            {
                member = new Member { AccountId = account, CreatedAt = Now, UpdatedAt = Now };
                db.Members.Add(member);
            }

            member.StripeCustomerId = customerId;
            member.CustomerInGuardianName = true;
            member.GuardianName = "Marta Tutora";
            member.GuardianEmail = guardianEmail;
            await db.SaveChangesAsync();
            return 0;
        });

    [Fact]
    public async Task Board_summary_is_sent_once_a_day_to_the_board_address_when_something_happened()
    {
        var account = await Host.NewAccountAsync();
        await JoinAsync(account); // a join created "now" is inside the 24 h window

        await RunRemindersAsync();
        await RunRemindersAsync();

        var summary = Assert.Single(Host.Mails.All, m => m.Template == "membership/board-daily-summary");
        Assert.Equal([BillingHost.BoardEmail], summary.To);
        Assert.Null(summary.AccountId);
        Assert.StartsWith("board-summary:", summary.DeduplicationKey, StringComparison.Ordinal);
        Assert.True((int)summary.Model["new_members"]! >= 1);
    }
}
