namespace Ams.Membership.Domain;

/// <summary>
/// Continuity of membership across periods (M3.3), for the League's eligibility rule: a gap of <b>48 hours or less</b>
/// between one period ending and the next starting is ignored (the member counts as continuously a member); a longer gap
/// is a real lapse and the competitions inside it do not count.
/// </summary>
internal static class MembershipContinuity
{
    /// <summary>Gaps up to and including this long are ignored.</summary>
    public static readonly TimeSpan MaxIgnoredGap = TimeSpan.FromHours(48);

    /// <summary>
    /// Merges periods into continuous spans: overlapping, touching or separated by at most <see cref="MaxIgnoredGap"/>.
    /// The result is ordered and non-overlapping. The merged span covers the ignored gap, so "was a member on this date" is
    /// a plain containment check against it.
    /// </summary>
    public static IReadOnlyList<PeriodSpan> Merge(IEnumerable<PeriodSpan> periods)
    {
        ArgumentNullException.ThrowIfNull(periods);
        var merged = new List<PeriodSpan>();
        foreach (var period in periods.OrderBy(p => p.StartsAt).ThenBy(p => p.EndsAt))
        {
            if (merged.Count > 0 && period.StartsAt - merged[^1].EndsAt <= MaxIgnoredGap)
            {
                var last = merged[^1];
                if (period.EndsAt > last.EndsAt)
                {
                    merged[^1] = last with { EndsAt = period.EndsAt };
                }
            }
            else
            {
                merged.Add(period);
            }
        }

        return merged;
    }

    /// <summary>Was the person a member (with ignorable gaps filled) at <paramref name="instant"/>?</summary>
    public static bool WasMemberAt(IEnumerable<PeriodSpan> periods, DateTimeOffset instant) =>
        Merge(periods).Any(s => s.Contains(instant));

    /// <summary>Start of the continuous run of membership that contains <paramref name="instant"/>, or null when not a member then.</summary>
    public static DateTimeOffset? ContinuousSince(IEnumerable<PeriodSpan> periods, DateTimeOffset instant) =>
        Merge(periods).FirstOrDefault(s => s.Contains(instant))?.StartsAt;
}
