namespace Ams.League.Domain;

/// <summary>SOR, positions and points of one competition for one track (league algorithms 2 and 3; reglamento 2).</summary>
internal static class CompetitionScoring
{
    /// <summary>
    /// Scores the <paramref name="entrants"/> (already filtered: eligible, not opted out, in the track). Per counted event held:
    /// the position in the last round the person reached; not competed in it: first-round participants + 1. Someone with no
    /// result in any counted event does not score and is left out. Order: SOR, then season SOR AMS, then WCA ID (only to list them
    /// in a stable order). Equal SOR share the shown position; points follow the tie-broken order:
    /// <c>max(X − (order − 1), 0) × multiplier</c>. A full tie (equal SOR and equal SOR AMS) gives everyone in it the points of
    /// the highest place they share, and the places below are skipped (board decision 2026-12-31).
    /// </summary>
    public static IReadOnlyList<CompetitionScore> Score(ScoringRules rules, IEnumerable<EventRound> rounds, IEnumerable<Entrant> entrants)
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(rounds);
        ArgumentNullException.ThrowIfNull(entrants);
        var counted = new HashSet<string>(rules.Events, StringComparer.Ordinal);
        var events = rounds
            .Where(r => counted.Contains(r.EventId) && r.Results.Count > 0)
            .GroupBy(r => r.EventId, StringComparer.Ordinal)
            .Select(g => g.OrderBy(r => r.Order).ToList())
            .ToList();

        var scored = new List<(Entrant Entrant, int Sor)>();
        foreach (var entrant in entrants)
        {
            var sor = 0;
            var competed = false;
            foreach (var eventRounds in events)
            {
                var position = eventRounds
                    .Select(r => r.Results.FirstOrDefault(x => x.WcaId == entrant.WcaId))
                    .LastOrDefault(x => x is not null)?.Position;
                competed |= position is not null;
                sor += position ?? eventRounds[0].Results.Count + 1;
            }

            if (competed)
            {
                scored.Add((entrant, sor));
            }
        }

        var ordered = scored
            .OrderBy(s => s.Sor)
            .ThenBy(s => s.Entrant.SorAms)
            .ThenBy(s => s.Entrant.WcaId, StringComparer.Ordinal)
            .ToList();
        var multiplier = (int)rules.Category;
        var result = new List<CompetitionScore>(ordered.Count);
        foreach (var division in ordered.GroupBy(s => s.Entrant.Division))
        {
            var members = division.ToList();
            for (var i = 0; i < members.Count; i++)
            {
                var (entrant, sor) = members[i];
                var sameSor = members.Where(m => m.Sor == sor).ToList();
                var firstOfFullTie = members.FindIndex(m => m.Sor == sor && m.Entrant.SorAms == entrant.SorAms);
                var tied = sameSor.Count > 1;
                result.Add(new CompetitionScore(
                    entrant.WcaId,
                    entrant.Division,
                    sor,
                    OverallPosition: 1 + ordered.Count(s => s.Sor < sor),
                    DivisionPosition: 1 + members.Count(m => m.Sor < sor),
                    DivisionOrder: i + 1,
                    Tied: tied,
                    TieBreakSorAms: tied ? entrant.SorAms : null,
                    Points: Math.Max(rules.MaxPoints - firstOfFullTie, 0) * multiplier,
                    FullTie: sameSor.Count(m => m.Entrant.SorAms == entrant.SorAms) > 1));
            }
        }

        return result
            .OrderBy(r => r.Division)
            .ThenBy(r => r.DivisionOrder)
            .ToList();
    }
}
