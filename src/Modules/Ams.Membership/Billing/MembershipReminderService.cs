using Ams.Identity.Contracts;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.Membership.Notifications;
using Ams.Membership.Status;
using Ams.Stripe;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.Membership.Billing;

/// <summary>
/// The daily <c>membership-reminders</c> job (04:30 Madrid). Four independent parts; a failing item is logged and the rest
/// continue, and the job fails at the end so Hangfire retries it (everything is idempotent):
/// <list type="number">
/// <item>30-day renewal notice (<see cref="RenewalReminderPlanner.PlanRenewal"/>), marker <c>renewal_reminder_sent_at</c> on the period.</item>
/// <item>Abandoned checkout, 24 h and 7 d (<see cref="RenewalReminderPlanner.PlanAbandonedCheckout"/>), markers <c>checkout_reminder_*_sent_at</c>
/// on the member; only when the member is still not a member and Stripe says the session is not complete.</item>
/// <item>18th-birthday notice for members whose payments are still in the guardian's name; "sent once" is the e-mail
/// deduplication key <c>adult-payer:{accountId}</c> (the window is <see cref="AdultPayerNoticeRule.WindowDays"/> days).</item>
/// <item>Board summary of the last 24 hours; skipped when nothing happened or no board address is configured.</item>
/// </list>
/// Each mail is queued BEFORE its marker is saved, so a crash in between only repeats the (deduplicated) enqueue.
/// </summary>
internal sealed partial class MembershipReminderService(
    MembershipDbContext db,
    MembershipStateReader reader,
    MembershipMailer mailer,
    IIdentityApi identity,
    IStripeGateway stripe,
    GuardianPayerCheck payerCheck,
    TimeProvider time,
    ILogger<MembershipReminderService> logger)
{
    /// <summary>A period is a candidate for the 30-day notice when it ends within this many days (slack over 30 for the Madrid calendar).</summary>
    private const int RenewalLookaheadDays = 32;

    private static readonly TimeSpan AbandonedLookback = TimeSpan.FromDays(16);

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var queued = 0;
        var failed = 0;

        await Step(RenewalNoticesAsync, "renewal-notices");
        await Step(AbandonedCheckoutsAsync, "abandoned-checkouts");
        await Step(AdultPayerNoticesAsync, "adult-payer-notices");
        await Step(BoardSummaryAsync, "board-summary");

        LogDone(queued, failed);
        if (failed > 0)
        {
            throw new InvalidOperationException($"membership-reminders had {failed} failure(s); see the log. The job is idempotent: it will be retried.");
        }

        return queued;

        async Task Step(Func<DateTimeOffset, CancellationToken, Task<(int Queued, int Failed)>> step, string name)
        {
            try
            {
                var result = await step(now, ct);
                queued += result.Queued;
                failed += result.Failed;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                LogStepFailed(ex, name);
            }
        }
    }

    private async Task<(int Queued, int Failed)> RenewalNoticesAsync(DateTimeOffset now, CancellationToken ct)
    {
        var horizon = now.AddDays(RenewalLookaheadDays);
        var accountIds = await db.Periods.AsNoTracking()
            .Where(p => p.ClosedAt == null && p.RenewalReminderSentAt == null && p.EndsAt > now && p.EndsAt <= horizon)
            .Select(p => p.AccountId)
            .Distinct()
            .ToListAsync(ct);

        var (queued, failed) = (0, 0);
        foreach (var accountId in accountIds)
        {
            try
            {
                queued += await RenewalNoticeAsync(accountId, now, ct) ? 1 : 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                LogItemFailed(ex, "renewal-notice", accountId);
            }
        }

        return (queued, failed);
    }

    private async Task<bool> RenewalNoticeAsync(Guid accountId, DateTimeOffset now, CancellationToken ct)
    {
        var periods = await db.Periods.Where(p => p.AccountId == accountId).ToListAsync(ct);
        var subscription = await db.Subscriptions.AsNoTracking()
            .Where(s => s.AccountId == accountId)
            .OrderByDescending(s => s.CreatedAt)
            .Select(s => new SubscriptionFacts(s.Status, s.CancelAtPeriodEnd))
            .FirstOrDefaultAsync(ct);
        var facts = new MembershipFacts([.. periods.Select(p => new PeriodSpan(p.StartsAt, p.EndsAt))], subscription, null);

        // The marker lives on the period the planner picks: look it up first, then ask with its flag.
        var current = periods.Where(p => p.StartsAt <= now && now < p.EndsAt).OrderByDescending(p => p.EndsAt).FirstOrDefault();
        if (current is null)
        {
            return false;
        }

        var due = RenewalReminderPlanner.PlanRenewal(facts, current.RenewalReminderSentAt is not null, now);
        if (due is null)
        {
            return false;
        }

        var lastPayment = await db.Payments.AsNoTracking()
            .Where(p => p.AccountId == accountId && p.Kind == BillingValues.KindMembership && p.Status != BillingValues.PaymentFailed)
            .OrderByDescending(p => p.PaidAt)
            .Select(p => new { p.AmountGross, p.Currency })
            .FirstOrDefaultAsync(ct);

        var queued = await mailer.RenewalNoticeAsync(accountId, current.Id, due.Kind, due.PeriodEndsAt, lastPayment?.AmountGross, lastPayment?.Currency ?? "eur", ct);
        current.RenewalReminderSentAt = now;
        await db.SaveChangesAsync(ct);
        return queued;
    }

    private async Task<(int Queued, int Failed)> AbandonedCheckoutsAsync(DateTimeOffset now, CancellationToken ct)
    {
        var from = now - AbandonedLookback;
        var until = now - RenewalReminderPlanner.FirstAbandonedDelay;
        var accountIds = await db.Members.AsNoTracking()
            .Where(m => m.CheckoutSessionId != null && m.CheckoutStartedAt > from && m.CheckoutStartedAt <= until)
            .Select(m => m.AccountId)
            .ToListAsync(ct);

        var (queued, failed) = (0, 0);
        foreach (var accountId in accountIds)
        {
            try
            {
                queued += await AbandonedCheckoutAsync(accountId, now, ct) ? 1 : 0;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                LogItemFailed(ex, "abandoned-checkout", accountId);
            }
        }

        return (queued, failed);
    }

    private async Task<bool> AbandonedCheckoutAsync(Guid accountId, DateTimeOffset now, CancellationToken ct)
    {
        var member = await db.Members.FirstOrDefaultAsync(m => m.AccountId == accountId, ct);
        if (member is not { CheckoutSessionId: { } sessionId, CheckoutStartedAt: { } startedAt })
        {
            return false;
        }

        var snapshot = await reader.ReadAsync(accountId, ct);
        var attempt = new CheckoutAttempt(startedAt, member.CheckoutReminder24hSentAt, member.CheckoutReminder7dSentAt);
        if (RenewalReminderPlanner.PlanAbandonedCheckout(attempt, snapshot.IsMember, now) is not { } due)
        {
            return false;
        }

        // The webhook may not have arrived yet: a completed session is not abandoned.
        var session = await stripe.GetCheckoutSessionAsync(sessionId, ct);
        if (session is null || session.Status == "complete")
        {
            return false;
        }

        var after7Days = due == AbandonedCheckoutReminder.After7Days;
        var queued = await mailer.AbandonedCheckoutAsync(accountId, sessionId, after7Days, ct);
        if (after7Days)
        {
            member.CheckoutReminder7dSentAt = now;
        }
        else
        {
            member.CheckoutReminder24hSentAt = now;
        }

        await db.SaveChangesAsync(ct);
        return queued;
    }

    private async Task<(int Queued, int Failed)> AdultPayerNoticesAsync(DateTimeOffset now, CancellationToken ct)
    {
        var today = MadridTime.DateOf(now);
        var candidates = await db.Members.AsNoTracking()
            .Where(m => m.CustomerInGuardianName && m.StripeCustomerId != null)
            .ToListAsync(ct);

        var (queued, failed) = (0, 0);
        foreach (var member in candidates)
        {
            try
            {
                var age = await identity.GetAgeAsync(member.AccountId, ct);
                if (age is null || age.IsMinor || !AdultPayerNoticeRule.IsDue(age.BirthDate, today))
                {
                    continue;
                }

                if (await payerCheck.StillInGuardianNameAsync(member, ct))
                {
                    queued += await mailer.AdultPayerNoticeAsync(member.AccountId, ct) ? 1 : 0;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed++;
                db.ChangeTracker.Clear();
                LogItemFailed(ex, "adult-payer-notice", member.AccountId);
            }
        }

        return (queued, failed);
    }

    private async Task<(int Queued, int Failed)> BoardSummaryAsync(DateTimeOffset now, CancellationToken ct)
    {
        var since = now.AddHours(-24);
        var counts = new BoardSummaryCounts(
            await db.Periods.CountAsync(p => p.CreatedAt >= since && p.CreatedAt < now && p.Cause == BillingValues.CauseJoin, ct),
            await db.Periods.CountAsync(p => p.CreatedAt >= since && p.CreatedAt < now && p.Cause == BillingValues.CauseRenewal, ct),
            await db.Periods.CountAsync(p => p.ClosedAt >= since && p.ClosedAt < now
                && (p.EndCause == BillingValues.EndExpired || p.EndCause == BillingValues.EndCancelled), ct),
            await db.Subscriptions.CountAsync(s => s.LastPaymentFailedAt >= since && s.LastPaymentFailedAt < now, ct));
        if (counts.IsEmpty)
        {
            return (0, 0);
        }

        return (await mailer.BoardSummaryAsync(MadridTime.DateOf(now), counts, ct) ? 1 : 0, 0);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "membership-reminders: {Queued} e-mail(s) queued, {Failed} failure(s)")]
    private partial void LogDone(int queued, int failed);

    [LoggerMessage(Level = LogLevel.Error, Message = "membership-reminders step {Step} failed")]
    private partial void LogStepFailed(Exception exception, string step);

    [LoggerMessage(Level = LogLevel.Error, Message = "membership-reminders {Step} failed for account {AccountId}")]
    private partial void LogItemFailed(Exception exception, string step, Guid accountId);
}
