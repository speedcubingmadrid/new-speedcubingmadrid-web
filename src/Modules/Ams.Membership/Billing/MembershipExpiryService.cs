using Ams.Membership.Contracts;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.Membership.Notifications;
using Ams.SharedKernel.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.Membership.Billing;

/// <summary>
/// The <c>membership-expire</c> job (M3.5). Looks at every open period whose <c>ends_at</c> has passed and, per account:
/// a period followed by a contiguous one is simply closed (no lapse); a period of an account still in "payment pending"
/// (Stripe retrying, <see cref="MembershipStateCalculator.RetryGrace"/>) is left open; any other is closed with
/// <c>end_cause = expired</c> (or <c>cancelled</c> when the subscription was cancelled) and <see cref="MembershipEnded"/> is
/// published. Closed periods are never touched again, so running the job twice changes nothing. One transaction per account;
/// an account that fails does not stop the others (the job then fails at the end so Hangfire retries it).
/// </summary>
internal sealed partial class MembershipExpiryService(MembershipDbContext db, MembershipMailer mailer, TimeProvider time, ILogger<MembershipExpiryService> logger)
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
        var subscription = await db.Subscriptions.AsNoTracking()
            .Where(s => s.AccountId == accountId)
            .OrderByDescending(s => s.CreatedAt)
            .Select(s => new SubscriptionFacts(s.Status, s.CancelAtPeriodEnd))
            .FirstOrDefaultAsync(ct);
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

    [LoggerMessage(Level = LogLevel.Information, Message = "membership-expire: {Accounts} account(s) with ended open periods, {Ended} membership(s) ended, {Failed} failed")]
    private partial void LogDone(int accounts, int ended, int failed);

    [LoggerMessage(Level = LogLevel.Error, Message = "membership-expire failed for account {AccountId}")]
    private partial void LogAccountFailed(Exception exception, Guid accountId);
}
