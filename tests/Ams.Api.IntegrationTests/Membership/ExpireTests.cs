using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Membership.Contracts;
using Ams.Membership.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests.Membership;

/// <summary>M3.5: the <c>membership-expire</c> job (<see cref="IMembershipJobs"/>) against a real PostgreSQL.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class ExpireTests(ApiFixture fixture)
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private BillingHost Host => BillingHost.Plain(fixture);

    private async Task AddPeriodAsync(Guid account, DateTimeOffset start, DateTimeOffset end, string cause = BillingValues.CauseJoin) =>
        await Host.WithDb(async db =>
        {
            db.Periods.Add(new MembershipPeriod { Id = Guid.CreateVersion7(), AccountId = account, StartsAt = start, EndsAt = end, Cause = cause, CreatedAt = start });
            await db.SaveChangesAsync();
            return 0;
        });

    private async Task AddSubscriptionAsync(Guid account, string status, bool cancelAtPeriodEnd = false) =>
        await Host.WithDb(async db =>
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

    private async Task<int> RunJobAsync()
    {
        await using var scope = Host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMembershipJobs>().ExpirePeriodsAsync();
    }

    private Task<List<MembershipPeriod>> PeriodsAsync(Guid account) =>
        Host.WithDb(db => db.Periods.AsNoTracking().Where(p => p.AccountId == account).OrderBy(p => p.StartsAt).ToListAsync());

    [Fact]
    public async Task A_lapsed_period_is_closed_as_expired_once_and_the_job_is_idempotent()
    {
        var account = await Host.NewAccountAsync();
        await AddPeriodAsync(account, Now.AddYears(-1).AddDays(-10), Now.AddDays(-10));
        await AddSubscriptionAsync(account, "unpaid");

        Assert.True(await RunJobAsync() >= 1);
        var period = Assert.Single(await PeriodsAsync(account));
        Assert.NotNull(period.ClosedAt);
        Assert.Equal(BillingValues.EndExpired, period.EndCause);
        Assert.Equal(Now.AddDays(-10), period.EndsAt, TimeSpan.FromMilliseconds(1)); // the end is the paid end, not the job time
        Assert.Equal(1, await Host.OutboxCountAsync(account, "MembershipEnded"));

        var closedAt = period.ClosedAt;
        await RunJobAsync();
        await RunJobAsync();
        period = Assert.Single(await PeriodsAsync(account));
        Assert.Equal(closedAt, period.ClosedAt);
        Assert.Equal(1, await Host.OutboxCountAsync(account, "MembershipEnded"));
    }

    [Fact]
    public async Task A_renewed_period_is_closed_without_ending_the_membership()
    {
        var account = await Host.NewAccountAsync();
        var firstEnd = Now.AddDays(-30);
        await AddPeriodAsync(account, firstEnd.AddYears(-1), firstEnd);
        await AddPeriodAsync(account, firstEnd, firstEnd.AddYears(1), BillingValues.CauseRenewal);

        await RunJobAsync();

        var periods = await PeriodsAsync(account);
        Assert.NotNull(periods[0].ClosedAt);
        Assert.Null(periods[0].EndCause);
        Assert.Null(periods[1].ClosedAt); // still running
        Assert.Equal(0, await Host.OutboxCountAsync(account, "MembershipEnded"));
    }

    [Fact]
    public async Task A_cancelled_subscription_ends_as_cancelled()
    {
        var account = await Host.NewAccountAsync();
        await AddPeriodAsync(account, Now.AddYears(-1).AddDays(-2), Now.AddDays(-2));
        await AddSubscriptionAsync(account, "canceled");

        await RunJobAsync();

        Assert.Equal(BillingValues.EndCancelled, Assert.Single(await PeriodsAsync(account)).EndCause);
    }

    [Fact]
    public async Task A_failing_renewal_is_left_open_until_stripe_cancels()
    {
        var account = await Host.NewAccountAsync();
        await AddPeriodAsync(account, Now.AddYears(-1).AddDays(-20), Now.AddDays(-20));
        var before = await ActiveInPublicListAsync();
        await AddSubscriptionAsync(account, "past_due");
        Assert.Equal(before + 1, await ActiveInPublicListAsync()); // still counted in the public list

        await RunJobAsync();
        var period = Assert.Single(await PeriodsAsync(account));
        Assert.Null(period.ClosedAt);
        Assert.Equal(0, await Host.OutboxCountAsync(account, "MembershipEnded"));

        // Stripe gave up and cancelled: the same job now closes it.
        var lapsed = await Host.NewAccountAsync();
        await AddPeriodAsync(lapsed, Now.AddYears(-1).AddDays(-20), Now.AddDays(-20));
        await AddSubscriptionAsync(lapsed, "canceled");
        await RunJobAsync();
        Assert.Equal(BillingValues.EndCancelled, Assert.Single(await PeriodsAsync(lapsed)).EndCause);
    }

    [Fact]
    public async Task A_member_about_to_be_charged_is_not_expired_by_the_night_job()
    {
        // Stripe charges about an hour after the period ends; the job may run in between.
        var account = await Host.NewAccountAsync();
        await AddPeriodAsync(account, Now.AddYears(-1).AddMinutes(-30), Now.AddMinutes(-30));
        await AddSubscriptionAsync(account, "active");

        await RunJobAsync();

        Assert.Null(Assert.Single(await PeriodsAsync(account)).ClosedAt);
        Assert.Equal(0, await Host.OutboxCountAsync(account, "MembershipEnded"));
    }

    [Fact]
    public async Task The_night_job_asks_stripe_when_a_cancellation_webhook_was_lost()
    {
        // Paid through the fake, so Stripe knows the subscription; then it fails and Stripe cancels it, but no webhook arrives.
        var account = await Host.NewAccountAsync();
        var session = await Host.StartCheckoutAsync(account);
        var done = Host.Fake.CompleteCheckout(session.Id, "Ana García");
        await AddPeriodAsync(account, Now.AddYears(-1).AddDays(-30), Now.AddDays(-30));
        await Host.WithDb(async db =>
        {
            db.Subscriptions.Add(new Subscription { Id = Guid.CreateVersion7(), AccountId = account, StripeCustomerId = done.CustomerId, StripeSubscriptionId = done.SubscriptionId, Status = "past_due", CreatedAt = Now, UpdatedAt = Now });
            return await db.SaveChangesAsync();
        });
        var remote = (await Host.Fake.GetSubscriptionAsync(done.SubscriptionId, CancellationToken.None))!;

        Host.Fake.SetSubscription(remote with { Status = "past_due" });
        await RunJobAsync();
        Assert.Null(Assert.Single(await PeriodsAsync(account)).ClosedAt);

        Host.Fake.SetSubscription(remote with { Status = "canceled", EndedAt = Now });
        await RunJobAsync();
        Assert.NotNull(Assert.Single(await PeriodsAsync(account)).ClosedAt);
        Assert.Equal(1, await Host.OutboxCountAsync(account, "MembershipEnded"));
        Assert.Equal("canceled", await Host.WithDb(db => db.Subscriptions.AsNoTracking().Where(s => s.AccountId == account).Select(s => s.Status).SingleAsync()));
    }

    /// <summary>A fresh (uncached) count of the public list.</summary>
    private async Task<int> ActiveInPublicListAsync()
    {
        using var cache = new Ams.Membership.PublicList.PublicMembersCache(Host.Services.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        return (await cache.GetAsync(CancellationToken.None)).TotalActive;
    }

    [Fact]
    public async Task A_running_period_is_never_touched()
    {
        var account = await Host.NewAccountAsync();
        await AddPeriodAsync(account, Now.AddDays(-5), Now.AddYears(1).AddDays(-5));

        await RunJobAsync();

        Assert.Null(Assert.Single(await PeriodsAsync(account)).ClosedAt);
        Assert.Equal(0, await Host.OutboxCountAsync(account, "MembershipEnded"));
    }
}
