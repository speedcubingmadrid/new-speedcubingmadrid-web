using Ams.Membership.Contracts;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.Membership.Notifications;
using Ams.SharedKernel.Outbox;
using Ams.Stripe;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.Membership.Billing;

/// <summary>
/// The <c>membership-expire</c> job (M3.5). Looks at every open period whose <c>ends_at</c> has passed and, per account:
/// a period followed by a contiguous one is simply closed (no lapse); the last period of an account whose renewal Stripe may
/// still charge (<see cref="SubscriptionFacts.KeepsMembership"/>, read again from Stripe here in case a webhook was lost) is left
/// open; any other is closed with
/// <c>end_cause = expired</c> (or <c>cancelled</c> when the subscription was cancelled) and <see cref="MembershipEnded"/> is
/// published. Closed periods are never touched again, so running the job twice changes nothing. One transaction per account;
/// an account that fails does not stop the others (the job then fails at the end so Hangfire retries it).
/// </summary>
internal sealed partial class MembershipExpiryService(MembershipDbContext db, IStripeGateway stripe, MembershipMailer mailer, TimeProvider time, ILogger<MembershipExpiryService> logger)
{
    public async Task<int> ExpirePeriodsAsync(CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        var accountIds = await db.Periods
            .Where(p => p.ClosedAt == null && p.EndsAt <= now)
            .Select(p => p.AccountId)
            .Distinct()
            .ToListAsync(cancellationToken);

        var ended = 0;
        var failed = 0;
        foreach (var accountId in accountIds)
        {
            try
            {
                ended += await ExpireAccountAsync(accountId, now, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                LogAccountFailed(ex, accountId);
            }
        }

        LogDone(accountIds.Count, ended, failed);
        if (failed > 0)
        {
            throw new InvalidOperationException($"membership-expire failed for {failed} account(s); see the log. The job is idempotent: it will be retried.");
        }

        return ended;
    }

    private async Task<int> ExpireAccountAsync(Guid accountId, DateTimeOffset now, CancellationToken ct)
    {
        var periods = await db.Periods.Where(p => p.AccountId == accountId).OrderBy(p => p.StartsAt).ToListAsync(ct);
        var local = await db.Subscriptions
            .Where(s => s.AccountId == accountId)
            .OrderByDescending(s => s.CreatedAt)
            .FirstOrDefaultAsync(ct);
        if (local is not null && FactsOf(local).KeepsMembership)
        {
            await RefreshFromStripeAsync(local, now, ct);
        }

        var subscription = local is null ? null : FactsOf(local);
        var spans = periods.Select(p => new PeriodSpan(p.StartsAt, p.EndsAt)).ToList();

        var ended = 0;
        foreach (var period in periods.Where(p => p.ClosedAt is null))
        {
            var decision = BillingPlanner.DecideExpiry(new PeriodSpan(period.StartsAt, period.EndsAt), spans, subscription, now);
            switch (decision.Action)
            {
                case ExpiryAction.Superseded:
                    period.ClosedAt = now;
                    break;
                case ExpiryAction.Expire:
                    period.ClosedAt = now;
                    // A reason on a still-open period marks a termination the board scheduled for the end of the period.
                    var cause = period.EndReason is not null ? BillingValues.EndTerminated : decision.Cause!;
                    period.EndCause = cause;
                    db.Set<OutboxMessage>().Add(OutboxMessage.From(new MembershipEnded(now, accountId, period.EndsAt, cause)));
                    // Queued before the save (keyed by the period): a failed save is retried with the same key. The board summary counts
                    // these closes from the database (closed_at), so nothing else is recorded here.
                    await mailer.EndedAsync(accountId, period.Id, period.EndsAt, ct);
                    ended++;
                    break;
                default:
                    break; // NotYet / KeepForRetry: leave it open.
            }
        }

        await db.SaveChangesAsync(ct);
        return ended;
    }

    private static SubscriptionFacts FactsOf(Subscription s) => new(s.Status, s.CancelAtPeriodEnd);

    /// <summary>
    /// Stripe decides when a subscription ends and we only copy it, so before trusting a subscription that keeps a membership
    /// alive it is read again: a lost webhook must not leave somebody a member for ever. When Stripe cannot answer, the copy stands.
    /// </summary>
    private async Task RefreshFromStripeAsync(Subscription local, DateTimeOffset now, CancellationToken ct)
    {
        StripeSubscription? remote;
        try
        {
            remote = await stripe.GetSubscriptionAsync(local.StripeSubscriptionId, ct);
        }
        catch (Exception ex) when (ex is StripeGatewayException or StripeNotConfiguredException)
        {
            LogStripeUnavailable(ex, local.StripeSubscriptionId);
            return;
        }

        if (remote is null)
        {
            LogStripeUnknown(local.StripeSubscriptionId);
            return;
        }

        if (local.Status != remote.Status || local.CancelAtPeriodEnd != remote.CancelAtPeriodEnd)
        {
            LogRefreshed(local.StripeSubscriptionId, local.Status, remote.Status);
            local.Status = remote.Status;
            local.CancelAtPeriodEnd = remote.CancelAtPeriodEnd;
            local.CurrentPeriodEnd = remote.CurrentPeriodEnd;
            local.EndedAt = remote.EndedAt;
            local.UpdatedAt = now;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "membership-expire: Stripe could not be asked about subscription {SubscriptionId}; the local copy is used")]
    private partial void LogStripeUnavailable(Exception exception, string subscriptionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "membership-expire: Stripe does not know subscription {SubscriptionId}; the local copy is used")]
    private partial void LogStripeUnknown(string subscriptionId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "membership-expire: subscription {SubscriptionId} was {LocalStatus} here and {StripeStatus} at Stripe (a webhook was missed); corrected")]
    private partial void LogRefreshed(string subscriptionId, string localStatus, string stripeStatus);

    [LoggerMessage(Level = LogLevel.Information, Message = "membership-expire: {Accounts} account(s) with ended open periods, {Ended} membership(s) ended, {Failed} failed")]
    private partial void LogDone(int accounts, int ended, int failed);

    [LoggerMessage(Level = LogLevel.Error, Message = "membership-expire failed for account {AccountId}")]
    private partial void LogAccountFailed(Exception exception, Guid accountId);
}
