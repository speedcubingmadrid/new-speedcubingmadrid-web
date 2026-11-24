namespace Ams.Membership.Domain;

/// <summary>Counts of the board's daily summary (the last 24 hours before the 04:30 run). No personal data.</summary>
internal sealed record BoardSummaryCounts(int NewMembers, int Renewals, int Ended, int PaymentFailures)
{
    /// <summary>Nothing happened: no mail is sent.</summary>
    public bool IsEmpty => NewMembers == 0 && Renewals == 0 && Ended == 0 && PaymentFailures == 0;
}

/// <summary>When an 18th-birthday notice is due (pure date rule; the job loads the facts).</summary>
internal static class AdultPayerNoticeRule
{
    /// <summary>The notice is due from the 18th birthday on, and still for this many days after it (the job may have missed runs).</summary>
    public const int WindowDays = 7;

    public static bool IsDue(DateOnly birthDate, DateOnly today)
    {
        var turned18 = birthDate.AddYears(18);
        return today >= turned18 && today <= turned18.AddDays(WindowDays);
    }
}
