using System.Text.Json;
using System.Text.RegularExpressions;
using Ams.Competitions.Contracts;
using Ams.Identity.Contracts;
using Ams.League.Domain;
using Ams.League.Infrastructure;
using Ams.Membership.Contracts;
using Ams.SharedKernel.Results;
using Span = Ams.League.Domain.MembershipSpan;
using Microsoft.EntityFrameworkCore;

namespace Ams.League.Application;

/// <summary>What the board sets for a season.</summary>
internal sealed record SeasonInput(
    string Code,
    string Name,
    DateOnly StartsOn,
    DateOnly EndsOn,
    int MaxPerDivision,
    int MaxPoints,
    int FamilyMaxPoints,
    IReadOnlyList<string>? Events = null,
    IReadOnlyList<string>? FamilyEvents = null);

/// <summary>Summary of a start proposal.</summary>
internal sealed record StartProposal(int Standard, int Family, bool FamilyHeld, IReadOnlyList<int> DivisionSizes);

/// <summary>
/// Season set-up (phase 2): create and configure a season, its competitions and categories, and the start proposal
/// (participants, SOR AMS start snapshots, divisions) that the board reviews before confirming.
/// </summary>
internal sealed partial class SeasonSetupService(
    LeagueDbContext db,
    ICompetitionsApi competitions,
    IIdentityApi identity,
    IMembershipApi membership,
    PersonRanksProvider ranks,
    TimeProvider time)
{
    public async Task<Result<Guid>> CreateAsync(SeasonInput input, CancellationToken ct)
    {
        if (Validate(input) is { } error)
        {
            return Result.Failure<Guid>(error);
        }

        if (await db.Seasons.AnyAsync(s => s.Code == input.Code, ct))
        {
            return Result.Failure<Guid>(Error.Conflict("season_code_taken", "Another season has this code."));
        }

        var season = new Season { Id = Guid.CreateVersion7(), CreatedAt = time.GetUtcNow() };
        Apply(season, input);
        db.Seasons.Add(season);
        await db.SaveChangesAsync(ct);
        return Result.Success(season.Id);
    }

    public async Task<Result> UpdateAsync(Guid seasonId, SeasonInput input, CancellationToken ct)
    {
        var season = await db.Seasons.FirstOrDefaultAsync(s => s.Id == seasonId, ct);
        if (season is null)
        {
            return Result.Failure(NotFound);
        }

        if (season.Status != SeasonStatus.Draft)
        {
            return Result.Failure(Error.Conflict("season_not_draft", "Only a season that has not started can be changed."));
        }

        if (Validate(input) is { } error)
        {
            return Result.Failure(error);
        }

        if (await db.Seasons.AnyAsync(s => s.Code == input.Code && s.Id != seasonId, ct))
        {
            return Result.Failure(Error.Conflict("season_code_taken", "Another season has this code."));
        }

        Apply(season, input);
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    /// <summary>
    /// Adds (or re-categorizes) a competition of the season. It must start inside the season and not be cancelled. Returns true
    /// when an already processed competition changed category: its points must be recomputed (<c>rescore_pending</c>).
    /// </summary>
    public async Task<Result<bool>> SetCompetitionAsync(Guid seasonId, string competitionId, CompetitionCategory category, CancellationToken ct)
    {
        var season = await db.Seasons.FirstOrDefaultAsync(s => s.Id == seasonId, ct);
        if (season is null)
        {
            return Result.Failure<bool>(NotFound);
        }

        if (season.Status == SeasonStatus.Closed)
        {
            return Result.Failure<bool>(Error.Conflict("season_closed", "The season is closed."));
        }

        if (!Enum.IsDefined(category))
        {
            return Result.Failure<bool>(Error.Validation("category_invalid", "Category must be bronze, silver or gold."));
        }

        var competition = await competitions.GetCompetitionAsync(competitionId.Trim(), fetchIfUnknown: true, ct);
        if (competition is null)
        {
            return Result.Failure<bool>(Error.NotFound("competition_not_found", "The WCA has no competition with this id."));
        }

        if (competition.IsCancelled)
        {
            return Result.Failure<bool>(Error.Validation("competition_cancelled", "Cancelled competitions do not count."));
        }

        if (competition.StartDate < season.StartsOn || competition.StartDate > season.EndsOn)
        {
            return Result.Failure<bool>(Error.Validation("competition_outside_season", "The competition does not start inside the season."));
        }

        var row = await db.SeasonCompetitions.FirstOrDefaultAsync(c => c.SeasonId == seasonId && c.CompetitionId == competition.Id, ct);
        if (row is null)
        {
            row = new SeasonCompetition { SeasonId = seasonId, CompetitionId = competition.Id, AddedAt = time.GetUtcNow() };
            db.SeasonCompetitions.Add(row);
        }

        row.Name = competition.Name;
        row.StartDate = competition.StartDate;
        row.EndDate = competition.EndDate;
        var recompute = row.ProcessedAt is not null && row.Category != (int)category;
        row.Category = (int)category;
        row.RescorePending |= recompute;
        await db.RemovedCompetitions.Where(r => r.SeasonId == seasonId && r.CompetitionId == competition.Id).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        return Result.Success(row.RescorePending);
    }

    /// <summary>Takes a competition out of a season (its results go with it). The caller rewrites the standings when running.</summary>
    public async Task<Result<bool>> RemoveCompetitionAsync(Guid seasonId, string competitionId, CancellationToken ct)
    {
        var season = await db.Seasons.AsNoTracking().FirstOrDefaultAsync(s => s.Id == seasonId, ct);
        if (season is null)
        {
            return Result.Failure<bool>(NotFound);
        }

        if (season.Status is SeasonStatus.Closed or SeasonStatus.Closing)
        {
            return Result.Failure<bool>(Error.Conflict("season_closed", "The season is closed."));
        }

        var removed = await db.SeasonCompetitions.Where(c => c.SeasonId == seasonId && c.CompetitionId == competitionId).ExecuteDeleteAsync(ct);
        if (removed > 0 && !await db.RemovedCompetitions.AnyAsync(r => r.SeasonId == seasonId && r.CompetitionId == competitionId, ct))
        {
            // Remembered so the nightly job does not add it again.
            db.RemovedCompetitions.Add(new RemovedCompetition { SeasonId = seasonId, CompetitionId = competitionId, RemovedAt = time.GetUtcNow() });
            await db.SaveChangesAsync(ct);
        }

        return removed == 0
            ? Result.Failure<bool>(Error.NotFound("competition_not_in_season", "The competition is not in the season."))
            : Result.Success(season.Status == SeasonStatus.Running);
    }

    /// <summary>
    /// Computes (or recomputes) the start proposal of a draft season: participants are the members with a WCA ID who are not
    /// opted out and are members at the season start (or now, when later); SOR AMS start snapshots per track over the season
    /// max rankings; divisions keep the previous resulting division (or by SOR AMS on the first season or a rebalance).
    /// </summary>
    public async Task<Result<StartProposal>> ProposeStartAsync(Guid seasonId, bool rebalance, CancellationToken ct)
    {
        var season = await db.Seasons.FirstOrDefaultAsync(s => s.Id == seasonId, ct);
        if (season is null)
        {
            return Result.Failure<StartProposal>(NotFound);
        }

        if (season.Status != SeasonStatus.Draft)
        {
            return Result.Failure<StartProposal>(Error.Conflict("season_not_draft", "The season has already started."));
        }

        var now = time.GetUtcNow();
        var start = MadridTime.StartOfDay(season.StartsOn);
        var at = start > now ? start : now;
        var linked = await identity.GetWcaIdsAsync(ct);
        var optedOut = await db.OptOuts.Select(o => o.AccountId).ToListAsync(ct);
        var spans = await membership.GetMembershipSpansAsync(linked.Keys.ToList(), at.AddHours(-49), ct);
        var people = linked
            .Where(kv => !optedOut.Contains(kv.Key)
                && spans.TryGetValue(kv.Key, out var s)
                && Eligibility.Merge(s.Select(x => new Span(x.StartsAt, x.EndsAt))).Any(m => m.Start <= at && m.End > at))
            .ToDictionary(kv => kv.Key, kv => kv.Value);

        var history = await PreviousAsync(season, people.Keys.ToList(), ct);
        var personRanks = await ranks.GetAsync(people.Values, ct);
        people = people.Where(kv => personRanks[kv.Value].Found).ToDictionary(kv => kv.Key, kv => kv.Value);

        await db.Participants.Where(p => p.SeasonId == seasonId).ExecuteDeleteAsync(ct);
        await db.SorAmsSnapshots.Where(s => s.SeasonId == seasonId && s.Kind == SorAmsKind.Start).ExecuteDeleteAsync(ct);
        await db.MaxRankingsSnapshots.Where(s => s.SeasonId == seasonId && s.Kind == SorAmsKind.Start).ExecuteDeleteAsync(ct);

        var engineRanks = people.Values.Select(id => personRanks[id].ToEngine()).ToList();
        // Familiares carries over from the last season played, unless an approved request effective by this season says
        // otherwise (PR 4b).
        var requested = await FamilyRequestService.RequestedTracksAsync(db, season.StartsOn, people.Keys.ToList(), ct);
        var family = people
            .Where(kv => requested.TryGetValue(kv.Key, out var track)
                ? track == TrackCode.Family
                : history.TryGetValue(kv.Key, out var h) && h.Track == TrackCode.Family)
            .Select(kv => kv.Key)
            .ToHashSet();
        var tracks = new[]
        {
            (Track: TrackCode.Standard, Events: (IReadOnlyCollection<string>)season.Events),
            (Track: TrackCode.Family, Events: season.FamilyEvents),
        };
        var sorAms = new Dictionary<Guid, long>();
        foreach (var (track, events) in tracks)
        {
            var max = SorAms.MaxRankings(events, engineRanks, ZeroFallback(events));
            var maxRow = new MaxRankingsSnapshot
            {
                Id = Guid.CreateVersion7(),
                SeasonId = seasonId,
                Track = track,
                Kind = SorAmsKind.Start,
                Ranks = SerializeMax(max),
                CalculatedAt = now,
            };
            db.MaxRankingsSnapshots.Add(maxRow);
            foreach (var (accountId, wcaId) in people.Where(kv => family.Contains(kv.Key) == (track == TrackCode.Family)))
            {
                var value = SorAms.Of(events, personRanks[wcaId].ToEngine(), max);
                sorAms[accountId] = value;
                db.SorAmsSnapshots.Add(new SorAmsSnapshot
                {
                    Id = Guid.CreateVersion7(),
                    SeasonId = seasonId,
                    AccountId = accountId,
                    WcaId = wcaId,
                    Track = track,
                    Kind = SorAmsKind.Start,
                    Value = value,
                    Ranks = SerializeRanks(personRanks[wcaId], events),
                    MaxRankingsSnapshotId = maxRow.Id,
                    CalculatedAt = now,
                });
            }
        }

        var candidates = people
            .Where(kv => !family.Contains(kv.Key))
            .Select(kv => new Divisions.Candidate(
                kv.Key.ToString(),
                sorAms[kv.Key],
                rebalance ? null : history.TryGetValue(kv.Key, out var h) ? h.StandardDivision : null))
            .ToList();
        var divisions = rebalance
            ? Divisions.BySorAms(candidates, season.MaxPerDivision, season.MaxPoints)
            : Divisions.Continue(candidates, season.MaxPerDivision, season.MaxPoints);
        foreach (var (accountId, wcaId) in people)
        {
            var isFamily = family.Contains(accountId);
            db.Participants.Add(new Participant
            {
                SeasonId = seasonId,
                AccountId = accountId,
                WcaId = wcaId,
                Name = personRanks[wcaId].Name,
                Track = isFamily ? TrackCode.Family : TrackCode.Standard,
                Division = isFamily ? 1 : divisions[accountId.ToString()],
                SorAms = sorAms[accountId],
                JoinedAs = SorAmsKind.Start,
                JoinedAt = now,
            });
        }

        season.Rebalanced = rebalance;
        season.FamilyHeld = Divisions.FamilyHeld(family.Count);
        season.ProposedAt = now;
        await db.SaveChangesAsync(ct);
        return Result.Success(new StartProposal(
            candidates.Count,
            family.Count,
            season.FamilyHeld,
            divisions.Values.GroupBy(d => d).OrderBy(g => g.Key).Select(g => g.Count()).ToList()));
    }

    /// <summary>Starts a draft season with its proposal: from now on competitions are scored and standings published.</summary>
    public async Task<Result> ConfirmStartAsync(Guid seasonId, CancellationToken ct)
    {
        var season = await db.Seasons.FirstOrDefaultAsync(s => s.Id == seasonId, ct);
        if (season is null)
        {
            return Result.Failure(NotFound);
        }

        if (season.Status != SeasonStatus.Draft || season.ProposedAt is null)
        {
            return Result.Failure(Error.Conflict("season_no_proposal", "Compute the start proposal first."));
        }

        if (await db.Seasons.AnyAsync(s => s.Id != seasonId && (s.Status == SeasonStatus.Running || s.Status == SeasonStatus.Closing), ct))
        {
            return Result.Failure(Error.Conflict("season_already_running", "Another season is running; close it first."));
        }

        season.Status = SeasonStatus.Running;
        season.StartedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return Result.Success();
    }

    internal static readonly Error NotFound = Error.NotFound("season_not_found", "No such season.");

    // "Un ránking superior al peor a nivel nacional" for events where no member has a result: any value gives the same order,
    // because it is added to every member alike (D-082). 0 keeps the numbers small.
    internal static Dictionary<string, EventRanks> ZeroFallback(IEnumerable<string> events) =>
        events.ToDictionary(e => e, _ => new EventRanks(0, 0), StringComparer.Ordinal);

    internal static string SerializeMax(MaxRankings max) => JsonSerializer.Serialize(
        max.Average.Keys.ToDictionary(e => e, e => new StoredRanks(max.Average[e], max.Single[e])),
        PersonRanksProvider.Json);

    internal static string SerializeRanks(PersonRanksView person, IEnumerable<string> events) => JsonSerializer.Serialize(
        events.Where(person.Ranks.ContainsKey).ToDictionary(e => e, e => person.Ranks[e]),
        PersonRanksProvider.Json);

    /// <summary>
    /// Last season each account played before this one: its track, and the resulting division of the last standard season
    /// (a member back from Familiares returns to it; null = never played the standard league).
    /// </summary>
    internal async Task<Dictionary<Guid, (string Track, int? StandardDivision)>> PreviousAsync(Season season, List<Guid> accounts, CancellationToken ct)
    {
        var rows = await (
            from st in db.Standings
            join s in db.Seasons on st.SeasonId equals s.Id
            where s.Status == SeasonStatus.Closed && s.EndsOn < season.StartsOn && accounts.Contains(st.AccountId)
            select new { st.AccountId, st.Track, st.NextDivision, s.EndsOn })
            .ToListAsync(ct);
        return rows
            .GroupBy(r => r.AccountId)
            .ToDictionary(g => g.Key, g =>
            {
                var ordered = g.OrderByDescending(r => r.EndsOn).ToList();
                var standard = ordered.FirstOrDefault(r => r.Track == TrackCode.Standard);
                return (ordered[0].Track, standard is null ? (int?)null : standard.NextDivision);
            });
    }

    private static void Apply(Season season, SeasonInput input)
    {
        season.Code = input.Code.Trim();
        season.Name = input.Name.Trim();
        season.StartsOn = input.StartsOn;
        season.EndsOn = input.EndsOn;
        season.MaxPerDivision = input.MaxPerDivision;
        season.MaxPoints = input.MaxPoints;
        season.FamilyMaxPoints = input.FamilyMaxPoints;
        season.Events = (input.Events ?? LeagueEvents.DefaultStandard).Distinct(StringComparer.Ordinal).ToList();
        season.FamilyEvents = (input.FamilyEvents ?? LeagueEvents.DefaultFamily).Distinct(StringComparer.Ordinal).ToList();
        season.ProposedAt = null;
    }

    private static Error? Validate(SeasonInput input)
    {
        if (!CodePattern().IsMatch(input.Code?.Trim() ?? string.Empty))
        {
            return Error.Validation("season_code_invalid", "Code: 2-32 lowercase letters, digits or hyphens.");
        }

        if (string.IsNullOrWhiteSpace(input.Name) || input.Name.Trim().Length > 120)
        {
            return Error.Validation("season_name_invalid", "Name: 1-120 characters.");
        }

        if (input.EndsOn < input.StartsOn)
        {
            return Error.Validation("season_dates_invalid", "The season ends before it starts.");
        }

        if (Divisions.Validate(input.MaxPerDivision, input.MaxPoints, input.FamilyMaxPoints) is [var first, ..])
        {
            return Error.Validation(first, "Invalid division size or points (X between half of N and N - 1).");
        }

        foreach (var list in new[] { input.Events, input.FamilyEvents })
        {
            if (list is not null && (list.Count == 0 || list.Any(e => !LeagueEvents.Known.Contains(e))))
            {
                return Error.Validation("season_events_invalid", "Events must be known WCA event ids.");
            }
        }

        return null;
    }

    [GeneratedRegex("^[a-z0-9-]{2,32}$")]
    private static partial Regex CodePattern();
}
