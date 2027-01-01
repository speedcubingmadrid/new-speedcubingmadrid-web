namespace Ams.League.Domain;

/// <summary>Season set-up rules: validation, divisions at the start and mid-season placement (league algorithm 5; reglamento 4, 5).</summary>
internal static class Divisions
{
    /// <summary>Familiares only exists with at least this many participants.</summary>
    public const int MinFamilyParticipants = 3;

    /// <summary>A person to place at the start of a season.</summary>
    /// <param name="PreviousDivision">Resulting division (after promotions and relegations) of the last season they played; null
    /// = never played.</param>
    internal sealed record Candidate(string WcaId, long SorAms, int? PreviousDivision = null);

    /// <summary>
    /// Board values of a season: N &gt;= 2; X between half of N (rounded up) and N − 1 (reglamento 2: "menor que el máximo …
    /// nunca menor que la mitad"); the Familiares maximum points above 0. Returns error codes, empty when valid.
    /// </summary>
    public static IReadOnlyList<string> Validate(int maxPerDivision, int maxPoints, int familyMaxPoints)
    {
        var errors = new List<string>();
        if (maxPerDivision < 2)
        {
            errors.Add("max_per_division_too_small");
        }
        else if (maxPoints < (maxPerDivision + 1) / 2 || maxPoints > maxPerDivision - 1)
        {
            errors.Add("max_points_out_of_range");
        }

        if (familyMaxPoints < 1)
        {
            errors.Add("family_max_points_invalid");
        }

        return errors;
    }

    /// <summary>Whether Familiares is held this season.</summary>
    public static bool FamilyHeld(int familyParticipants) => familyParticipants >= MinFamilyParticipants;

    /// <summary>
    /// First season (or a board-requested rebalance): by SOR AMS, N per division; a last group smaller than X joins the
    /// previous division, since the last division has no maximum but needs X people.
    /// </summary>
    public static IReadOnlyDictionary<string, int> BySorAms(IEnumerable<Candidate> people, int maxPerDivision, int maxPoints)
    {
        ArgumentNullException.ThrowIfNull(people);
        var ordered = Ordered(people).ToList();
        var result = new Dictionary<string, int>(StringComparer.Ordinal);
        var divisions = Math.Max(1, ordered.Count / maxPerDivision + (ordered.Count % maxPerDivision >= maxPoints ? 1 : 0));
        for (var i = 0; i < ordered.Count; i++)
        {
            result[ordered[i].WcaId] = Math.Min(i / maxPerDivision + 1, divisions);
        }

        return result;
    }

    /// <summary>
    /// Following seasons: everyone keeps the resulting division of the last season they played (capped at the lowest division
    /// that has returning people); newcomers go to the first division whose worst SOR AMS is worse than theirs, else the last.
    /// New divisions are not made here: the close already split an overfull last division by points
    /// (<see cref="Standings.ResultingDivisions"/>). With no returning people it is the first-season rule.
    /// </summary>
    public static IReadOnlyDictionary<string, int> Continue(IEnumerable<Candidate> people, int maxPerDivision, int maxPoints)
    {
        ArgumentNullException.ThrowIfNull(people);
        var list = people.ToList();
        var returning = list.Where(p => p.PreviousDivision is not null).ToList();
        if (returning.Count == 0)
        {
            return BySorAms(list, maxPerDivision, maxPoints);
        }

        // Compact the returning divisions to 1..D (a division nobody came back to disappears).
        var compact = returning
            .Select(p => p.PreviousDivision!.Value)
            .Distinct()
            .Order()
            .Select((division, index) => (division, index))
            .ToDictionary(x => x.division, x => x.index + 1);
        var assigned = returning.ToDictionary(p => p.WcaId, p => compact[p.PreviousDivision!.Value], StringComparer.Ordinal);
        var worst = returning
            .GroupBy(p => assigned[p.WcaId])
            .ToDictionary(g => g.Key, g => g.Max(p => p.SorAms));
        foreach (var p in Ordered(list.Where(p => p.PreviousDivision is null)))
        {
            assigned[p.WcaId] = Place(p.SorAms, worst);
        }

        return assigned;
    }

    /// <summary>
    /// Mid-season join (reglamento 5): someone who played a past season goes to its resulting division (capped at the current
    /// last one); a newcomer to the first division whose worst SOR AMS is worse than theirs, else the last.
    /// </summary>
    /// <param name="current">Current standard participants of the season (division and season SOR AMS).</param>
    public static int PlaceMidSeason(long sorAms, int? previousDivision, IEnumerable<SeasonParticipant> current)
    {
        ArgumentNullException.ThrowIfNull(current);
        var worst = current
            .GroupBy(p => p.Division)
            .ToDictionary(g => g.Key, g => g.Max(p => p.SorAms));
        if (worst.Count == 0)
        {
            return 1;
        }

        return previousDivision is { } previous
            ? Math.Clamp(previous, 1, worst.Keys.Max())
            : Place(sorAms, worst);
    }

    private static int Place(long sorAms, Dictionary<int, long> worstByDivision)
    {
        foreach (var (division, worst) in worstByDivision.OrderBy(x => x.Key))
        {
            if (worst > sorAms)
            {
                return division;
            }
        }

        return worstByDivision.Keys.Max();
    }

    private static IOrderedEnumerable<Candidate> Ordered(IEnumerable<Candidate> people) =>
        people.OrderBy(p => p.SorAms).ThenBy(p => p.WcaId, StringComparer.Ordinal);
}
