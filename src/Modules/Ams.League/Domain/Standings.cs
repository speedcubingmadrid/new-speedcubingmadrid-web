namespace Ams.League.Domain;

/// <summary>Season standings and the promotion / relegation of the close (league algorithms 4 and 6; reglamento 2 and 4).</summary>
internal static class Standings
{
    /// <summary>Promotions from every division but the first, and the minimum relegations from every division but the last.</summary>
    public const int Promotions = 3;

    /// <inheritdoc cref="Promotions"/>
    public const int MinRelegations = 3;

    /// <summary>
    /// Points per division (competition points plus manual adjustments, everyone of the track listed, 0 included). Equal points
    /// share the rank (<c>RANK()</c>) and are flagged; the table order breaks them by season SOR AMS, then WCA ID. For the
    /// standard track the movement and the next division are filled (the zone during the season, the decision at the close);
    /// Familiares always stays.
    /// </summary>
    /// <param name="points">Points per WCA ID (competitions + adjustments); missing = 0.</param>
    /// <param name="maxPerDivision">N of the season.</param>
    /// <param name="maxPoints">X of the season: the last division is split when it would end with more than N + X.</param>
    /// <param name="promotionTieBreak">SOR AMS that breaks ties for the promotion places: the close SOR AMS at the close
    /// (reglamento 4); missing entries use the season SOR AMS.</param>
    public static IReadOnlyList<Standing> Compute(
        Track track,
        IEnumerable<SeasonParticipant> participants,
        IReadOnlyDictionary<string, int> points,
        int maxPerDivision,
        int maxPoints,
        IReadOnlyDictionary<string, long>? promotionTieBreak = null)
    {
        ArgumentNullException.ThrowIfNull(participants);
        ArgumentNullException.ThrowIfNull(points);
        var rows = participants
            .Select(p => new Row(p, points.TryGetValue(p.WcaId, out var v) ? v : 0))
            .ToList();
        var next = track == Track.Standard
            ? NextDivisions(rows, maxPerDivision, maxPoints, promotionTieBreak ?? new Dictionary<string, long>())
            : [];

        return rows
            .GroupBy(r => r.P.Division)
            .OrderBy(g => g.Key)
            .SelectMany(g => g
                .OrderByDescending(r => r.Points)
                .ThenBy(r => r.P.SorAms)
                .ThenBy(r => r.P.WcaId, StringComparer.Ordinal)
                .Select(r =>
                {
                    var nextDivision = next.TryGetValue(r.P.WcaId, out var n) ? n : r.P.Division;
                    return new Standing(
                        r.P.WcaId,
                        r.P.Division,
                        r.Points,
                        Rank: 1 + g.Count(o => o.Points > r.Points),
                        Tied: g.Count(o => o.Points == r.Points) > 1,
                        r.P.SorAms,
                        nextDivision < r.P.Division ? Movement.Up : nextDivision > r.P.Division ? Movement.Down : Movement.Stay,
                        nextDivision);
                }))
            .ToList();
    }

    /// <summary>The division each person plays next season after the close movements.</summary>
    public static IReadOnlyDictionary<string, int> ResultingDivisions(IEnumerable<Standing> closeStandings)
    {
        ArgumentNullException.ThrowIfNull(closeStandings);
        return closeStandings.ToDictionary(s => s.WcaId, s => s.NextDivision, StringComparer.Ordinal);
    }

    private sealed record Row(SeasonParticipant P, int Points);

    // Promotions: the first 3 of every division but the first (ties: promotion tie-break SOR AMS, lower wins).
    // Relegations: worked out top-down on the final standings before applying any, so nobody drops two divisions:
    // r(d) = max(3, size(d) − up(d) + up(d+1) + down(d−1) − N), never more than those not promoted. Relegation ties: the worse
    // (higher) season SOR AMS goes down first (reglamento 2).
    // New divisions (reglamento 4, board decision 2026-12-31): when the last division would end with more than N + X, the
    // people who would be relegated from it if it were not the last go to a new division: its own members not promoted, in
    // relegation order, until N are left (those just relegated into it are protected). A new division over N + X is split the
    // same way, by points.
    private static Dictionary<string, int> NextDivisions(
        List<Row> rows,
        int maxPerDivision,
        int maxPoints,
        IReadOnlyDictionary<string, long> promotionTieBreak)
    {
        var divisions = rows
            .GroupBy(r => r.P.Division)
            .OrderBy(g => g.Key)
            .Select(g => (Number: g.Key, Rows: g.ToList()))
            .ToList();
        var next = new Dictionary<string, int>(StringComparer.Ordinal);
        if (divisions.Count == 0)
        {
            return next;
        }

        var promoted = new List<HashSet<string>>();
        for (var d = 0; d < divisions.Count; d++)
        {
            var up = d == 0
                ? []
                : divisions[d].Rows
                    .OrderByDescending(r => r.Points)
                    .ThenBy(r => promotionTieBreak.TryGetValue(r.P.WcaId, out var t) ? t : r.P.SorAms)
                    .ThenBy(r => r.P.WcaId, StringComparer.Ordinal)
                    .Take(Promotions)
                    .Select(r => r.P.WcaId)
                    .ToHashSet(StringComparer.Ordinal);
            promoted.Add(up);
            foreach (var id in up)
            {
                next[id] = divisions[d - 1].Number;
            }
        }

        var relegatedFromAbove = 0;
        for (var d = 0; d < divisions.Count - 1; d++)
        {
            var staying = NotPromoted(divisions[d].Rows, promoted[d]);
            var needed = staying.Count + promoted[d + 1].Count + relegatedFromAbove - maxPerDivision;
            var count = Math.Min(Math.Max(MinRelegations, needed), staying.Count);
            foreach (var r in staying.Take(count))
            {
                next[r.P.WcaId] = divisions[d + 1].Number;
            }

            relegatedFromAbove = count;
        }

        var last = divisions[^1];
        var own = NotPromoted(last.Rows, promoted[^1]);
        var excess = own.Count + relegatedFromAbove - maxPerDivision;
        if (own.Count + relegatedFromAbove > maxPerDivision + maxPoints)
        {
            // In relegation order (worst first); the best of them stay highest.
            var down = own.Take(Math.Min(excess, own.Count)).Reverse().ToList();
            var division = last.Number + 1;
            while (down.Count > maxPerDivision + maxPoints)
            {
                foreach (var r in down.Take(maxPerDivision))
                {
                    next[r.P.WcaId] = division;
                }

                down = down.Skip(maxPerDivision).ToList();
                division++;
            }

            foreach (var r in down)
            {
                next[r.P.WcaId] = division;
            }
        }

        return next;
    }

    // Members of a division who were not promoted, in relegation order: fewest points first, then worse season SOR AMS.
    private static List<Row> NotPromoted(List<Row> rows, HashSet<string> promoted) => rows
        .Where(r => !promoted.Contains(r.P.WcaId))
        .OrderBy(r => r.Points)
        .ThenByDescending(r => r.P.SorAms)
        .ThenByDescending(r => r.P.WcaId, StringComparer.Ordinal)
        .ToList();
}
