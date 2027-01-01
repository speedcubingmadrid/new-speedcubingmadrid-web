namespace Ams.League.Domain;

/// <summary>Whether a member counts for a competition (technical spec, league algorithm 2 "Elegibilidad"; reglamento 5).</summary>
internal static class Eligibility
{
    /// <summary>Gaps between periods up to this long are ignored (reglamento 5: "más de 48h").</summary>
    public static readonly TimeSpan IgnoredGap = TimeSpan.FromHours(48);

    /// <summary>
    /// True when the member joined strictly before the competition's first day and was a member at its start: the periods are
    /// merged across gaps of 48 hours or less, and one merged span must start before <paramref name="firstDayStart"/> (the
    /// first day at 00:00 Madrid) and end after it. A same-day join does not count.
    /// </summary>
    public static bool WasMemberAt(IEnumerable<MembershipSpan> periods, DateTimeOffset firstDayStart)
    {
        ArgumentNullException.ThrowIfNull(periods);
        return Merge(periods).Any(s => s.Start < firstDayStart && s.End > firstDayStart);
    }

    /// <summary>The periods ordered and joined where the gap is 48 hours or less (or they overlap).</summary>
    public static IReadOnlyList<MembershipSpan> Merge(IEnumerable<MembershipSpan> periods)
    {
        ArgumentNullException.ThrowIfNull(periods);
        var merged = new List<MembershipSpan>();
        foreach (var p in periods.Where(p => p.End > p.Start).OrderBy(p => p.Start))
        {
            if (merged.Count > 0 && p.Start - merged[^1].End <= IgnoredGap)
            {
                var last = merged[^1];
                merged[^1] = last with { End = p.End > last.End ? p.End : last.End };
            }
            else
            {
                merged.Add(p);
            }
        }

        return merged;
    }
}
