using Ams.Competitions.Contracts;
using Ams.Identity.Contracts;
using Ams.League.Domain;
using Ams.League.Infrastructure;
using Ams.Membership.Contracts;
using Ams.Messaging.Contracts;
using Ams.SharedKernel.Configuration;
using Ams.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Span = Ams.League.Domain.MembershipSpan;

namespace Ams.League.Application;

/// <summary>What one nightly run of the running season did (stored as the job summary).</summary>
internal sealed record NightlySummary(
    int Joined,
    int Left,
    int WcaIdChanged,
    bool Rescored,
    int Processed,
    int NotPublished,
    int Failed,
    bool JoinsSkipped);

/// <summary>A mid-season join, for its e-mail.</summary>
internal sealed record MidSeasonJoin(Guid AccountId, string Track, int Division);

/// <summary>
/// The automatic part of the league (functional spec "Liga, en detalle"; PR 5, D-086), run by the <c>league-nightly</c>
/// recurring job at 01:45, after the competitions sync (01:15) and the WCA ID check (01:30):
/// <list type="number">
/// <item>Madrid competitions starting inside a draft or running season are added with the default category (Bronce) and
/// marked "categoría por confirmar"; those the board took out are not added again.</item>
/// <item>Participants of the running season follow the accounts: a member with a WCA ID who is not taking part joins
/// (mid-season join); a participant whose account lost its WCA ID leaves; a changed WCA ID leaves and joins again.</item>
/// <item>If anyone joined or left, every processed competition is rescored from its stored snapshot (the newcomer earns the
/// points of the competitions held while they were a member, as the functional spec says).</item>
/// <item>Competitions that ended before today, have a confirmed category and are not processed yet are processed when the
/// WCA has published their results; otherwise they are tried again the next night.</item>
/// </list>
/// </summary>
internal sealed partial class LeagueNightlyService(
    LeagueDbContext db,
    ICompetitionsApi competitions,
    IIdentityApi identity,
    IMembershipApi membership,
    PersonRanksProvider ranks,
    SeasonSetupService setup,
    SeasonScoringService scoring,
    IEmailService email,
    IOptions<AppOptions> app,
    TimeProvider time,
    ILogger<LeagueNightlyService> logger)
{
    /// <summary>
    /// Adds the stored Madrid competitions (no WCA call: the competitions sync already ran) that start inside a draft or
    /// running season, are not cancelled, and were not taken out by the board. Returns how many were added.
    /// </summary>
    public async Task<int> AddMadridCompetitionsAsync(CancellationToken ct)
    {
        var seasons = await db.Seasons.AsNoTracking()
            .Where(s => s.Status == SeasonStatus.Draft || s.Status == SeasonStatus.Running)
            .ToListAsync(ct);
        var now = time.GetUtcNow();
        var added = 0;
        foreach (var season in seasons)
        {
            var known = await db.SeasonCompetitions.Where(c => c.SeasonId == season.Id).Select(c => c.CompetitionId)
                .Concat(db.RemovedCompetitions.Where(r => r.SeasonId == season.Id).Select(r => r.CompetitionId))
                .ToListAsync(ct);
            var list = await competitions.ListAsync(season.StartsOn, season.EndsOn, madridOnly: true, ct);
            foreach (var c in list.Where(c => !c.IsCancelled && !known.Contains(c.Id)))
            {
                db.SeasonCompetitions.Add(new SeasonCompetition
                {
                    SeasonId = season.Id,
                    CompetitionId = c.Id,
                    Name = c.Name,
                    StartDate = c.StartDate,
                    EndDate = c.EndDate,
                    Category = (int)CompetitionCategory.Bronze,
                    AddedAt = now,
                });
                added++;
            }
        }

        await db.SaveChangesAsync(ct);
        if (added > 0)
        {
            LogCompetitionsAdded(added);
        }

        return added;
    }

    /// <summary>Participants, rescore and due competitions of the running season (the <c>nightly</c> league job).</summary>
    public async Task<Result<NightlySummary>> RunAsync(Guid seasonId, CancellationToken ct)
    {
        var season = await db.Seasons.FirstOrDefaultAsync(s => s.Id == seasonId, ct);
        if (season is null)
        {
            return Result.Failure<NightlySummary>(SeasonSetupService.NotFound);
        }

        if (season.Status != SeasonStatus.Running)
        {
            return Result.Failure<NightlySummary>(Error.Conflict("season_not_running", "Only a running season runs the nightly job."));
        }

        var sync = await SyncParticipantsAsync(season, ct);
        var rescored = false;
        if (sync.Joined.Count > 0 || sync.Left > 0)
        {
            // Familiares is held only with 3 or more participants (it can start or stop mid-season).
            var family = await db.Participants.CountAsync(p => p.SeasonId == seasonId && p.Track == TrackCode.Family, ct);
            await db.Seasons.Where(s => s.Id == seasonId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.FamilyHeld, Divisions.FamilyHeld(family)), ct);
            var rescore = await scoring.RescoreAsync(seasonId, ct);
            if (rescore.IsFailure)
            {
                return Result.Failure<NightlySummary>(rescore.Error);
            }

            rescored = true;
        }

        var today = MadridTime.DateOf(time.GetUtcNow());
        var due = await db.SeasonCompetitions.AsNoTracking()
            .Where(c => c.SeasonId == seasonId && ((c.ProcessedAt == null && c.EndDate < today) || c.RescorePending))
            .OrderBy(c => c.StartDate)
            .Select(c => new { c.CompetitionId })
            .ToListAsync(ct);
        int processed = 0, notPublished = 0, failed = 0;
        foreach (var c in due)
        {
            try
            {
                var result = await scoring.ProcessCompetitionAsync(seasonId, c.CompetitionId, refresh: false, ct);
                if (result.IsSuccess)
                {
                    processed++;
                }
                else if (result.Error.Code == "results_not_published")
                {
                    notPublished++;
                }
                else
                {
                    failed++;
                    LogCompetitionFailed(c.CompetitionId, result.Error.Code);
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                // The WCA did not answer: try again the next night.
                db.ChangeTracker.Clear();
                failed++;
                LogCompetitionFailed(c.CompetitionId, "wca_unavailable");
            }
        }

        foreach (var join in sync.Joined)
        {
            await NotifyJoinedAsync(season, join, ct);
        }

        return Result.Success(new NightlySummary(
            sync.Joined.Count,
            sync.Left - sync.Changed,
            sync.Changed,
            rescored,
            processed,
            notPublished,
            failed,
            sync.JoinsSkipped));
    }

    /// <summary>
    /// Makes the running season's participants follow the accounts. Leaves first (WCA ID removed, or changed: the old row
    /// goes and the person joins again with the new one), then joins: members now (48-hour gap rule) with a WCA ID that the
    /// WCA knows, not opted out, not taking part. A join takes the track decided by approved Familiares requests, else the
    /// last season played; SOR AMS over the season's start max rankings of that track (a <c>mid_season_join</c> snapshot);
    /// division 1 in Familiares, else <see cref="Divisions.PlaceMidSeason"/> with the last closed standard season's
    /// resulting division. If the WCA does not answer, the joins wait for the next night.
    /// </summary>
    private async Task<(List<MidSeasonJoin> Joined, int Left, int Changed, bool JoinsSkipped)> SyncParticipantsAsync(Season season, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var linked = await identity.GetWcaIdsAsync(ct);
        var participants = await db.Participants.Where(p => p.SeasonId == season.Id).ToListAsync(ct);
        var leaving = participants
            .Where(p => !linked.TryGetValue(p.AccountId, out var id) || !string.Equals(id, p.WcaId, StringComparison.Ordinal))
            .ToList();
        var changed = leaving.Count(p => linked.ContainsKey(p.AccountId));
        if (leaving.Count > 0)
        {
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            foreach (var p in leaving)
            {
                // Manual adjustments stay: they count again if the person comes back this season.
                await db.CompetitionResults.Where(r => r.SeasonId == season.Id && r.AccountId == p.AccountId).ExecuteDeleteAsync(ct);
                await db.Standings.Where(s => s.SeasonId == season.Id && s.AccountId == p.AccountId).ExecuteDeleteAsync(ct);
                await db.Participants.Where(x => x.SeasonId == season.Id && x.AccountId == p.AccountId).ExecuteDeleteAsync(ct);
            }

            await tx.CommitAsync(ct);
            db.ChangeTracker.Clear();
            LogLeft(leaving.Count, changed);
        }

        var staying = participants.Except(leaving).ToList();
        var takenAccounts = staying.Select(p => p.AccountId).ToHashSet();
        var takenIds = staying.Select(p => p.WcaId).ToHashSet(StringComparer.Ordinal);
        var optedOut = (await db.OptOuts.Select(o => o.AccountId).ToListAsync(ct)).ToHashSet();
        var candidates = linked
            .Where(kv => !takenAccounts.Contains(kv.Key) && !takenIds.Contains(kv.Value) && !optedOut.Contains(kv.Key))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
        if (candidates.Count == 0)
        {
            return ([], leaving.Count, changed, false);
        }

        var spans = await membership.GetMembershipSpansAsync(candidates.Keys.ToList(), now.AddHours(-49), ct);
        var people = candidates
            .Where(kv => spans.TryGetValue(kv.Key, out var s)
                && Eligibility.Merge(s.Select(x => new Span(x.StartsAt, x.EndsAt))).Any(m => m.Start <= now && m.End > now))
            .OrderBy(kv => kv.Value, StringComparer.Ordinal)
            .ToList();
        if (people.Count == 0)
        {
            return ([], leaving.Count, changed, false);
        }

        IReadOnlyDictionary<string, PersonRanksView> personRanks;
        try
        {
            personRanks = await ranks.GetAsync(people.Select(kv => kv.Value), ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            LogJoinsSkipped(ex);
            return ([], leaving.Count, changed, true);
        }

        people = people.Where(kv => personRanks.TryGetValue(kv.Value, out var r) && r.Found).ToList();
        var accounts = people.Select(kv => kv.Key).ToList();
        var requested = await FamilyRequestService.RequestedTracksAsync(db, season.StartsOn, accounts, ct);
        var history = await setup.PreviousAsync(season, accounts, ct);
        var maxRows = await db.MaxRankingsSnapshots.AsNoTracking()
            .Where(m => m.SeasonId == season.Id && m.Kind == SorAmsKind.Start)
            .ToListAsync(ct);
        var max = maxRows
            .GroupBy(m => m.Track)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.CalculatedAt).First());
        var current = staying
            .Where(p => p.Track == TrackCode.Standard)
            .Select(p => new SeasonParticipant(p.WcaId, p.Division, p.SorAms))
            .ToList();

        var joined = new List<MidSeasonJoin>();
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            foreach (var (accountId, wcaId) in people)
            {
                var track = requested.TryGetValue(accountId, out var t)
                    ? t
                    : history.TryGetValue(accountId, out var h) ? h.Track : TrackCode.Standard;
                if (!max.TryGetValue(track, out var maxRow))
                {
                    continue;
                }

                var events = track == TrackCode.Family ? season.FamilyEvents : season.Events;
                var person = personRanks[wcaId];
                var value = SorAms.Of(events, person.ToEngine(), FamilyRequestService.ParseMax(maxRow.Ranks));
                var division = track == TrackCode.Family
                    ? 1
                    : Divisions.PlaceMidSeason(value, history.TryGetValue(accountId, out var prev) ? prev.StandardDivision : null, current);
                db.SorAmsSnapshots.Add(new SorAmsSnapshot
                {
                    Id = Guid.CreateVersion7(),
                    SeasonId = season.Id,
                    AccountId = accountId,
                    WcaId = wcaId,
                    Track = track,
                    Kind = SorAmsKind.MidSeasonJoin,
                    Value = value,
                    Ranks = SeasonSetupService.SerializeRanks(person, events),
                    MaxRankingsSnapshotId = maxRow.Id,
                    CalculatedAt = now,
                });
                db.Participants.Add(new Participant
                {
                    SeasonId = season.Id,
                    AccountId = accountId,
                    WcaId = wcaId,
                    Name = person.Name,
                    Track = track,
                    Division = division,
                    SorAms = value,
                    JoinedAs = SorAmsKind.MidSeasonJoin,
                    JoinedAt = now,
                });
                if (track == TrackCode.Standard)
                {
                    current.Add(new SeasonParticipant(wcaId, division, value));
                }

                joined.Add(new MidSeasonJoin(accountId, track, division));
            }

            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        if (joined.Count > 0)
        {
            LogJoined(joined.Count);
        }

        return (joined, leaving.Count, changed, false);
    }

    /// <summary>"Ya participas en la Liga AMS": to the member with their own access and to their guardians.</summary>
    private async Task NotifyJoinedAsync(Season season, MidSeasonJoin join, CancellationToken ct)
    {
        if (await LeagueMail.RecipientsAsync(identity, join.AccountId, ct) is not { } recipients)
        {
            return;
        }

        var (firstName, to) = recipients;
        var family = join.Track == TrackCode.Family;
        var site = app.Value.PublicBaseUrl.TrimEnd('/');
        await email.EnqueueAsync(
            new TemplatedEmail(
                "league/joined",
                to,
                family ? "Ya participas en la División Familiares" : "Ya participas en la Liga AMS",
                new Dictionary<string, object?>
                {
                    ["first_name"] = firstName,
                    ["season_name"] = season.Name,
                    ["family"] = family,
                    ["division"] = join.Division,
                    ["league_url"] = site + (family ? "/liga/familiares" : "/liga"),
                    ["account_url"] = site + "/cuenta?tab=liga",
                },
                join.AccountId,
                "league",
                DeduplicationKey: $"league-joined:{season.Id}:{join.AccountId}"),
            ct);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "League nightly: {Count} Madrid competitions added (category to confirm)")]
    private partial void LogCompetitionsAdded(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "League nightly: {Count} participants left the running season ({Changed} with a changed WCA ID)")]
    private partial void LogLeft(int count, int changed);

    [LoggerMessage(Level = LogLevel.Information, Message = "League nightly: {Count} members joined the running season")]
    private partial void LogJoined(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "League nightly: the WCA did not answer; mid-season joins wait for the next night")]
    private partial void LogJoinsSkipped(Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "League nightly: competition {CompetitionId} not processed ({Code}); tried again the next night")]
    private partial void LogCompetitionFailed(string competitionId, string code);
}
