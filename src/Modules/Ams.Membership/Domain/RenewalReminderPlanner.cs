namespace Ams.Membership.Domain;

/// <summary>What the 30-day notice says (spec, <c>reminders</c> job).</summary>
internal enum RenewalNoticeKind
{
    /// <summary>The subscription will charge the member automatically on the end date.</summary>
    AutoCharge = 0,

    /// <summary>Nothing will be charged (cancellation scheduled, manual or migrated membership): invite them to renew.</summary>
    Invitation = 1,
}

/// <summary>The reminder a Checkout abandoned by the member is due.</summary>
internal enum AbandonedCheckoutReminder
{
    After24Hours = 0,
    After7Days = 1,
}

/// <summary>A Checkout the member opened and did not complete, with the reminders already queued for it.</summary>
internal sealed record CheckoutAttempt(
    DateTimeOffset StartedAt,
    DateTimeOffset? Reminder24hSentAt,
    DateTimeOffset? Reminder7dSentAt);

/// <summary>A renewal notice that is due now.</summary>
internal sealed record RenewalReminder(RenewalNoticeKind Kind, DateTimeOffset PeriodEndsAt);

/// <summary>
/// Decides which reminders the daily <c>reminders</c> job (04:30 Madrid) must queue (M3.3). Pure: the job loads the facts,
/// asks, sends, then stores the "sent" marker so the next run asks again with it set (idempotent, at most once each).
/// </summary>
internal static class RenewalReminderPlanner
{
    /// <summary>Days before the end of the period (Madrid calendar) from which the renewal notice is due.</summary>
    public const int RenewalNoticeDays = 30;

    public static readonly TimeSpan FirstAbandonedDelay = TimeSpan.FromHours(24);

    public static readonly TimeSpan SecondAbandonedDelay = TimeSpan.FromDays(7);

    /// <summary>A reminder this long after its due time is dropped (the job was down for a week): better silent than stale.</summary>
    public static readonly TimeSpan MissedReminderLimit = TimeSpan.FromDays(7);

    /// <summary>
    /// The 30-day notice for the paid period that covers <paramref name="now"/>, or null. Due on the day that is 30 calendar
    /// days before the end date and on every later day until the period ends (the job may have missed a run), once.
    /// Not due for a member whose renewal is already failing (the payment-failed e-mail covers that), nor when a later
    /// period already exists (already renewed).
    /// </summary>
    /// <param name="alreadySent">The marker stored on the period for this notice.</param>
    public static RenewalReminder? PlanRenewal(MembershipFacts facts, bool alreadySent, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (alreadySent)
        {
            return null;
        }

        var current = facts.Periods.Where(p => p.Contains(now)).OrderByDescending(p => p.EndsAt).FirstOrDefault();
        if (current is null || facts.Periods.Any(p => p.StartsAt >= current.EndsAt))
        {
            return null;
        }

        var daysLeft = PeriodCalculator.DaysLeft(current, MadridTime.DateOf(now));
        if (daysLeft > RenewalNoticeDays)
        {
            return null;
        }

        var subscription = facts.Subscription;
        if (subscription is { IsFailing: true })
        {
            return null;
        }

        var autoCharge = subscription is { CancelAtPeriodEnd: false, Status: "active" or "trialing" };
        return new RenewalReminder(autoCharge ? RenewalNoticeKind.AutoCharge : RenewalNoticeKind.Invitation, current.EndsAt);
    }

    /// <summary>
    /// The abandoned-payment reminder due for an open attempt, or null: 24 hours after it started and again after 7 days,
    /// "and no more". When the job is late and both are due, only the 7-day one is sent. A reminder more than
    /// <see cref="MissedReminderLimit"/> past its due time is dropped. Never for someone who is already a member.
    /// </summary>
    public static AbandonedCheckoutReminder? PlanAbandonedCheckout(CheckoutAttempt attempt, bool isMemberNow, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        if (isMemberNow)
        {
            return null;
        }

        var age = now - attempt.StartedAt;
        if (age >= SecondAbandonedDelay)
        {
            return attempt.Reminder7dSentAt is null && age < SecondAbandonedDelay + MissedReminderLimit
                ? AbandonedCheckoutReminder.After7Days
                : null;
        }

        if (age >= FirstAbandonedDelay)
        {
            return attempt.Reminder24hSentAt is null && attempt.Reminder7dSentAt is null
                ? AbandonedCheckoutReminder.After24Hours
                : null;
        }

        return null;
    }
}
