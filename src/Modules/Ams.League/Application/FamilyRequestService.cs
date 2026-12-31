using System.Text.Json;
using Ams.Identity.Contracts;
using Ams.League.Domain;
using Ams.League.Infrastructure;
using Ams.Membership.Contracts;
using Ams.Messaging.Contracts;
using Ams.SharedKernel.Configuration;
using Ams.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ams.League.Application;

/// <summary>A request as the member sees it in "Mi cuenta".</summary>
internal sealed record MyFamilyRequest(
    string Kind,
    string Status,
    string? Comment,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ResolvedAt,
    string? SeasonName,
    string? Reason);

/// <summary>
/// Familiares in "Mi cuenta": whether the member is (or will be) in Familiares, whether a request can be sent (<c>Blocked</c>:
/// no_wca_id, not_a_member, opted_out, pending; null = can ask), the pending request and the last resolved one.
/// </summary>
internal sealed record MyFamily(bool InFamily, string? Blocked, MyFamilyRequest? Pending, MyFamilyRequest? Last);

/// <summary>A request in the board inbox.</summary>
internal sealed record FamilyRequestItem(
    Guid Id,
    Guid AccountId,
    string Name,
    string? WcaId,
    string Kind,
    string Status,
    string? Comment,
    DateTimeOffset CreatedAt,
    string? RequestedByName,
    DateTimeOffset? ResolvedAt,
    string? SeasonName,
    string? Reason);

/// <summary>The inbox: requests (pending first) and how many people Familiares has in the current season.</summary>
internal sealed record FamilyRequestsView(IReadOnlyList<FamilyRequestItem> Items, string? SeasonName, int? FamilyParticipants);

/// <summary>A season the board can apply an approval from (running or draft), with the member's points there.</summary>
internal sealed record FamilySeasonOption(Guid Id, string Name, string Status, int? StandardPoints);

/// <summary>The member's place in the league now.</summary>
internal sealed record FamilyMemberLeague(string SeasonName, string Track, int Division, int Points, int? Rank);

/// <summary>Personal records of one event (WCA encoding) and whether it counts in Familiares.</summary>
internal sealed record FamilyProfileEvent(
    string EventId,
    bool Family,
    int? SingleBest,
    int? SingleWorldRank,
    int? SingleNationalRank,
    int? AverageBest,
    int? AverageWorldRank,
    int? AverageNationalRank);

/// <summary>The level the person would have in Familiares: SOR AMS and place among its participants by SOR AMS.</summary>
internal sealed record FamilyLevel(string SeasonName, long SorAms, int Position, int Of);

/// <summary>WCA profile for the board (from the 6-hour cache or the WCA).</summary>
internal sealed record FamilyProfile(
    string WcaId,
    string Name,
    int? CompetitionCount,
    int? FirstYear,
    IReadOnlyList<FamilyProfileEvent> Events,
    FamilyLevel? Level);

/// <summary>The request card in the panel.</summary>
internal sealed record FamilyRequestDetail(
    FamilyRequestItem Request,
    bool IsMember,
    FamilyMemberLeague? League,
    FamilyProfile? Profile,
    string? ProfileError,
    IReadOnlyList<FamilySeasonOption> Seasons);

/// <summary>Outcome of an approval: the running season to rescore, and whether a draft season's proposal was voided.</summary>
internal sealed record FamilyApproval(Guid AccountId, string Kind, Guid? RescoreSeasonId, bool ProposalReset);

/// <summary>
/// Familiares requests (phase 2, PR 4b; functional spec "División Familiares"): the member (or a guardian acting as them)
/// asks in "Mi cuenta" to join or leave; the board approves from a season (running: the track changes at once with a new SOR
/// AMS snapshot and everything is rescored; draft: applied by the start proposal) or rejects with a reason. The member is
/// told by e-mail either way. The track of a season is decided by the last approved request effective on or before it, else
/// by the last season played (<see cref="RequestedTracksAsync"/>).
/// </summary>
internal sealed class FamilyRequestService(
    LeagueDbContext db,
    IIdentityApi identity,
    IMembershipApi membership,
    PersonRanksProvider ranks,
    IEmailService email,
    IOptions<AppOptions> app,
    TimeProvider time)
{
    public const int MaxText = 500;

    private static readonly string[] Live = [SeasonStatus.Running, SeasonStatus.Closing];

    private static Error NotFound => Error.NotFound("family_request_not_found", "No such request.");

    /// <summary>
    /// Track decided by approved requests for a season starting on <paramref name="startsOn"/>: per account, the last approved
    /// request effective on or before it (join = family, leave = standard). Accounts without one are absent.
    /// </summary>
    public static async Task<Dictionary<Guid, string>> RequestedTracksAsync(
        LeagueDbContext db, DateOnly startsOn, IReadOnlyCollection<Guid>? accounts, CancellationToken ct)
    {
        var query =
            from r in db.FamilyRequests.AsNoTracking()
            join s in db.Seasons.AsNoTracking() on r.EffectiveSeasonId equals s.Id
            where r.Status == FamilyRequestStatus.Approved && s.StartsOn <= startsOn
            select new { r.AccountId, r.Kind, s.StartsOn, r.ResolvedAt };
        if (accounts is not null)
        {
            query = query.Where(r => accounts.Contains(r.AccountId));
        }

        var rows = await query.ToListAsync(ct);
        return rows
            .GroupBy(r => r.AccountId)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(r => r.StartsOn).ThenByDescending(r => r.ResolvedAt).First().Kind == FamilyRequestKind.Join
                    ? TrackCode.Family
                    : TrackCode.Standard);
    }

    /// <summary>
    /// Whether the account is (or, by an approval for a coming season, will be) in Familiares: the last approved request, else
    /// the running season, else the last season played.
    /// </summary>
    public async Task<bool> InFamilyAsync(Guid accountId, CancellationToken ct)
    {
        var last = await (
            from r in db.FamilyRequests.AsNoTracking()
            join s in db.Seasons.AsNoTracking() on r.EffectiveSeasonId equals s.Id
            where r.AccountId == accountId && r.Status == FamilyRequestStatus.Approved
            orderby s.StartsOn descending, r.ResolvedAt descending
            select r.Kind).FirstOrDefaultAsync(ct);
        if (last is not null)
        {
            return last == FamilyRequestKind.Join;
        }

        var track = await (
            from p in db.Participants.AsNoTracking()
            join s in db.Seasons.AsNoTracking() on p.SeasonId equals s.Id
            where p.AccountId == accountId && Live.Contains(s.Status)
            select p.Track).FirstOrDefaultAsync(ct)
            ?? await (
                from st in db.Standings.AsNoTracking()
                join s in db.Seasons.AsNoTracking() on st.SeasonId equals s.Id
                where st.AccountId == accountId && s.Status == SeasonStatus.Closed
                orderby s.EndsOn descending
                select st.Track).FirstOrDefaultAsync(ct);
        return track == TrackCode.Family;
    }

    public async Task<MyFamily> StateAsync(Guid accountId, CancellationToken ct)
    {
        var requests = await (
            from r in db.FamilyRequests.AsNoTracking()
            where r.AccountId == accountId
            join s in db.Seasons.AsNoTracking() on r.EffectiveSeasonId equals s.Id into seasons
            from s in seasons.DefaultIfEmpty()
            orderby r.CreatedAt descending
            select new { Request = r, SeasonName = s == null ? null : s.Name })
            .Take(10)
            .ToListAsync(ct);
        var pending = requests.FirstOrDefault(x => x.Request.Status == FamilyRequestStatus.Pending);
        var last = requests.FirstOrDefault(x => x.Request.Status is FamilyRequestStatus.Approved or FamilyRequestStatus.Rejected);
        var blocked = pending is not null ? "pending" : await BlockedAsync(accountId, ct);
        return new MyFamily(
            await InFamilyAsync(accountId, ct),
            blocked,
            pending is null ? null : Mine(pending.Request, pending.SeasonName),
            last is null ? null : Mine(last.Request, last.SeasonName));
    }

    /// <summary>The member (or a guardian, <paramref name="by"/>) asks to join or leave Familiares.</summary>
    public async Task<Result<Guid>> CreateAsync(Guid accountId, string kind, string? comment, Guid by, CancellationToken ct)
    {
        if (kind is not (FamilyRequestKind.Join or FamilyRequestKind.Leave))
        {
            return Result.Failure<Guid>(Error.Validation("family_kind_invalid", "Kind must be join or leave."));
        }

        var text = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim();
        if (text is { Length: > MaxText })
        {
            return Result.Failure<Guid>(Error.Validation("family_comment_too_long", "The comment is too long."));
        }

        if (await db.FamilyRequests.AnyAsync(r => r.AccountId == accountId && r.Status == FamilyRequestStatus.Pending, ct))
        {
            return Result.Failure<Guid>(Error.Conflict("family_request_pending", "There is already a pending request."));
        }

        if (await BlockedAsync(accountId, ct) is { } blocked)
        {
            return Result.Failure<Guid>(Error.Conflict(blocked, "The member cannot ask now."));
        }

        var inFamily = await InFamilyAsync(accountId, ct);
        if (inFamily != (kind == FamilyRequestKind.Leave))
        {
            return Result.Failure<Guid>(Error.Conflict("family_request_invalid", inFamily ? "Already in Familiares." : "Not in Familiares."));
        }

        var request = new FamilyRequest
        {
            Id = Guid.CreateVersion7(),
            AccountId = accountId,
            Kind = kind,
            Comment = text,
            RequestedBy = by,
            CreatedAt = time.GetUtcNow(),
        };
        db.FamilyRequests.Add(request);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Two requests at once: the partial unique index keeps one pending.
            return Result.Failure<Guid>(Error.Conflict("family_request_pending", "There is already a pending request."));
        }

        return Result.Success(request.Id);
    }

    /// <summary>The member withdraws the pending request.</summary>
    public async Task<Result<Guid>> CancelAsync(Guid accountId, Guid by, CancellationToken ct)
    {
        var request = await db.FamilyRequests.FirstOrDefaultAsync(r => r.AccountId == accountId && r.Status == FamilyRequestStatus.Pending, ct);
        if (request is null)
        {
            return Result.Failure<Guid>(NotFound);
        }

        request.Status = FamilyRequestStatus.Cancelled;
        request.ResolvedAt = time.GetUtcNow();
        request.ResolvedBy = by;
        await db.SaveChangesAsync(ct);
        return Result.Success(request.Id);
    }

    public async Task<FamilyRequestsView> ListAsync(CancellationToken ct)
    {
        var pending = await Query().Where(x => x.Request.Status == FamilyRequestStatus.Pending).OrderBy(x => x.Request.CreatedAt).ToListAsync(ct);
        var resolved = await Query()
            .Where(x => x.Request.Status != FamilyRequestStatus.Pending)
            .OrderByDescending(x => x.Request.ResolvedAt)
            .Take(100)
            .ToListAsync(ct);
        var rows = pending.Concat(resolved).ToList();
        var people = await identity.GetPeopleAsync(
            rows.SelectMany(x => new[] { x.Request.AccountId, x.Request.RequestedBy ?? x.Request.AccountId }).Distinct().ToList(), ct);
        var season = await CurrentSeasonAsync(ct);
        int? family = season is null
            ? null
            : await db.Participants.CountAsync(p => p.SeasonId == season.Id && p.Track == TrackCode.Family, ct);
        return new FamilyRequestsView([.. rows.Select(x => Item(x.Request, x.SeasonName, people))], season?.Name, family);
    }

    public async Task<FamilyRequestDetail?> DetailAsync(Guid requestId, CancellationToken ct)
    {
        var row = await Query().FirstOrDefaultAsync(x => x.Request.Id == requestId, ct);
        if (row is null)
        {
            return null;
        }

        var request = row.Request;
        var people = await identity.GetPeopleAsync([request.AccountId, request.RequestedBy ?? request.AccountId], ct);
        var item = Item(request, row.SeasonName, people);
        var now = time.GetUtcNow();
        var isMember = await IsMemberAsync(request.AccountId, now, ct);

        FamilyMemberLeague? league = null;
        var current = await CurrentSeasonAsync(ct);
        if (current is not null
            && await db.Participants.AsNoTracking().FirstOrDefaultAsync(p => p.SeasonId == current.Id && p.AccountId == request.AccountId, ct) is { } me)
        {
            var standing = await db.Standings.AsNoTracking().FirstOrDefaultAsync(s => s.SeasonId == current.Id && s.AccountId == request.AccountId, ct);
            league = new FamilyMemberLeague(current.Name, me.Track, me.Division, standing?.Points ?? 0, standing?.Rank);
        }

        var options = await db.Seasons.AsNoTracking()
            .Where(s => s.Status == SeasonStatus.Running || s.Status == SeasonStatus.Draft)
            .OrderBy(s => s.StartsOn)
            .Select(s => new { s.Id, s.Name, s.Status })
            .ToListAsync(ct);
        var points = await db.Standings.AsNoTracking()
            .Where(s => s.AccountId == request.AccountId && s.Track == TrackCode.Standard && options.Select(o => o.Id).Contains(s.SeasonId))
            .ToDictionaryAsync(s => s.SeasonId, s => s.Points, ct);
        var seasons = options
            .Select(o => new FamilySeasonOption(o.Id, o.Name, o.Status, points.TryGetValue(o.Id, out var p) ? p : null))
            .ToList();

        FamilyProfile? profile = null;
        string? error = null;
        var wcaId = people.TryGetValue(request.AccountId, out var person) ? person.WcaId : null;
        if (wcaId is null)
        {
            error = "no_wca_id";
        }
        else
        {
            try
            {
                profile = await ProfileAsync(wcaId, ct);
            }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException or TaskCanceledException && !ct.IsCancellationRequested)
            {
                error = "wca_unavailable";
            }
        }

        return new FamilyRequestDetail(item, isMember, league, profile, error, seasons);
    }

    /// <summary>
    /// Approves a pending request from a running or draft season. Running season: the track changes now (SOR AMS of the new
    /// track as a <c>mid_season_join</c> snapshot over the season's start maximums; a leaver goes back to their last division
    /// or is placed by SOR AMS) and the caller queues the rescore. Draft season: a computed start proposal is voided.
    /// </summary>
    public async Task<Result<FamilyApproval>> ApproveAsync(Guid requestId, Guid seasonId, Guid? by, CancellationToken ct)
    {
        var request = await db.FamilyRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null)
        {
            return Result.Failure<FamilyApproval>(NotFound);
        }

        if (request.Status != FamilyRequestStatus.Pending)
        {
            return Result.Failure<FamilyApproval>(Error.Conflict("family_request_not_pending", "The request is already resolved."));
        }

        var season = await db.Seasons.FirstOrDefaultAsync(s => s.Id == seasonId, ct);
        if (season is null || season.Status is not (SeasonStatus.Running or SeasonStatus.Draft))
        {
            return Result.Failure<FamilyApproval>(Error.Conflict("family_season_invalid", "Choose the running season or one not started yet."));
        }

        var now = time.GetUtcNow();
        Guid? rescore = null;
        var reset = false;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (season.Status == SeasonStatus.Running)
        {
            var target = request.Kind == FamilyRequestKind.Join ? TrackCode.Family : TrackCode.Standard;
            var participant = await db.Participants.FirstOrDefaultAsync(p => p.SeasonId == season.Id && p.AccountId == request.AccountId, ct);
            if (participant is not null && participant.Track != target)
            {
                await MoveAsync(season, participant, target, now, ct);
                rescore = season.Id;
            }
        }
        else if (season.ProposedAt is not null)
        {
            season.ProposedAt = null;
            reset = true;
        }

        request.Status = FamilyRequestStatus.Approved;
        request.EffectiveSeasonId = season.Id;
        request.ResolvedBy = by;
        request.ResolvedAt = now;
        await db.SaveChangesAsync(ct);
        if (rescore is not null)
        {
            season.FamilyHeld = Divisions.FamilyHeld(
                await db.Participants.CountAsync(p => p.SeasonId == season.Id && p.Track == TrackCode.Family, ct));
            await db.SaveChangesAsync(ct);
        }

        await tx.CommitAsync(ct);
        await NotifyAsync(request, season.Name, ct);
        return Result.Success(new FamilyApproval(request.AccountId, request.Kind, rescore, reset));
    }

    public async Task<Result<FamilyRequest>> RejectAsync(Guid requestId, string? reason, Guid? by, CancellationToken ct)
    {
        var text = reason?.Trim() ?? string.Empty;
        if (text.Length is < 3 or > MaxText)
        {
            return Result.Failure<FamilyRequest>(Error.Validation("family_reason_invalid", "Reason: 3-500 characters."));
        }

        var request = await db.FamilyRequests.FirstOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null)
        {
            return Result.Failure<FamilyRequest>(NotFound);
        }

        if (request.Status != FamilyRequestStatus.Pending)
        {
            return Result.Failure<FamilyRequest>(Error.Conflict("family_request_not_pending", "The request is already resolved."));
        }

        request.Status = FamilyRequestStatus.Rejected;
        request.Reason = text;
        request.ResolvedBy = by;
        request.ResolvedAt = time.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await NotifyAsync(request, null, ct);
        return Result.Success(request);
    }

    /// <summary>Number of pending requests (panel home).</summary>
    public Task<int> PendingCountAsync(CancellationToken ct) =>
        db.FamilyRequests.CountAsync(r => r.Status == FamilyRequestStatus.Pending, ct);

    internal static MaxRankings ParseMax(string json)
    {
        var stored = JsonSerializer.Deserialize<Dictionary<string, StoredRanks>>(json, PersonRanksProvider.Json) ?? [];
        return new MaxRankings(
            stored.ToDictionary(x => x.Key, x => x.Value.Average ?? 0, StringComparer.Ordinal),
            stored.ToDictionary(x => x.Key, x => x.Value.Single ?? 0, StringComparer.Ordinal));
    }

    /// <summary>Moves a participant of a running season to the other track (the rescore rewrites results and standings).</summary>
    private async Task MoveAsync(Season season, Participant participant, string target, DateTimeOffset now, CancellationToken ct)
    {
        var events = target == TrackCode.Family ? season.FamilyEvents : season.Events;
        var maxRow = await db.MaxRankingsSnapshots.AsNoTracking()
            .Where(m => m.SeasonId == season.Id && m.Track == target && m.Kind == SorAmsKind.Start)
            .OrderByDescending(m => m.CalculatedAt)
            .FirstAsync(ct);
        var person = (await ranks.GetAsync([participant.WcaId], ct))[participant.WcaId];
        var value = SorAms.Of(events, person.ToEngine(), ParseMax(maxRow.Ranks));
        db.SorAmsSnapshots.Add(new SorAmsSnapshot
        {
            Id = Guid.CreateVersion7(),
            SeasonId = season.Id,
            AccountId = participant.AccountId,
            WcaId = participant.WcaId,
            Track = target,
            Kind = SorAmsKind.MidSeasonJoin,
            Value = value,
            Ranks = SeasonSetupService.SerializeRanks(person, events),
            MaxRankingsSnapshotId = maxRow.Id,
            CalculatedAt = now,
        });

        var division = 1;
        if (target == TrackCode.Standard)
        {
            var current = await db.Participants.AsNoTracking()
                .Where(p => p.SeasonId == season.Id && p.Track == TrackCode.Standard && p.AccountId != participant.AccountId)
                .Select(p => new SeasonParticipant(p.WcaId, p.Division, p.SorAms))
                .ToListAsync(ct);
            var previous = await (
                from st in db.Standings.AsNoTracking()
                join s in db.Seasons.AsNoTracking() on st.SeasonId equals s.Id
                where st.AccountId == participant.AccountId && st.Track == TrackCode.Standard && s.Status == SeasonStatus.Closed
                orderby s.EndsOn descending
                select (int?)st.NextDivision).FirstOrDefaultAsync(ct);
            division = Divisions.PlaceMidSeason(value, previous, current);
        }

        participant.Track = target;
        participant.Division = division;
        participant.SorAms = value;
        await db.CompetitionResults.Where(r => r.SeasonId == season.Id && r.AccountId == participant.AccountId).ExecuteDeleteAsync(ct);
        await db.Standings.Where(s => s.SeasonId == season.Id && s.AccountId == participant.AccountId).ExecuteDeleteAsync(ct);
    }

    private async Task<FamilyProfile> ProfileAsync(string wcaId, CancellationToken ct)
    {
        var (view, records, count) = await ranks.GetProfileAsync(wcaId, ct);
        var season = await CurrentSeasonAsync(ct)
            ?? await db.Seasons.AsNoTracking().Where(s => s.Status == SeasonStatus.Draft && s.ProposedAt != null).OrderBy(s => s.StartsOn).FirstOrDefaultAsync(ct);
        var familyEvents = season?.FamilyEvents ?? [.. LeagueEvents.DefaultFamily];
        var events = records
            .Select(r => new FamilyProfileEvent(
                r.Key,
                familyEvents.Contains(r.Key),
                r.Value.SingleBest,
                r.Value.SingleWorldRank,
                r.Value.SingleNationalRank,
                r.Value.AverageBest,
                r.Value.AverageWorldRank,
                r.Value.AverageNationalRank))
            .OrderByDescending(e => e.Family)
            .ThenBy(e => LeagueEvents.Order(e.EventId))
            .ToList();

        FamilyLevel? level = null;
        if (season is not null
            && await db.MaxRankingsSnapshots.AsNoTracking()
                .Where(m => m.SeasonId == season.Id && m.Track == TrackCode.Family && m.Kind == SorAmsKind.Start)
                .OrderByDescending(m => m.CalculatedAt)
                .FirstOrDefaultAsync(ct) is { } max)
        {
            var value = SorAms.Of(familyEvents, view.ToEngine(), ParseMax(max.Ranks));
            var others = await db.Participants.AsNoTracking()
                .Where(p => p.SeasonId == season.Id && p.Track == TrackCode.Family && p.WcaId != wcaId)
                .Select(p => p.SorAms)
                .ToListAsync(ct);
            level = new FamilyLevel(season.Name, value, others.Count(o => o < value) + 1, others.Count + 1);
        }

        return new FamilyProfile(wcaId, view.Name, count, FirstYear(wcaId), events, level);
    }

    /// <summary>A WCA ID starts with the year of the person's first competition.</summary>
    internal static int? FirstYear(string wcaId) =>
        wcaId.Length >= 4 && int.TryParse(wcaId.AsSpan(0, 4), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var year)
            ? year
            : null;

    private async Task<string?> BlockedAsync(Guid accountId, CancellationToken ct)
    {
        if (!(await identity.GetWcaIdsAsync(ct)).ContainsKey(accountId))
        {
            return "no_wca_id";
        }

        if (!await IsMemberAsync(accountId, time.GetUtcNow(), ct))
        {
            return "not_a_member";
        }

        return await db.OptOuts.AnyAsync(o => o.AccountId == accountId, ct) ? "opted_out" : null;
    }

    private async Task<bool> IsMemberAsync(Guid accountId, DateTimeOffset now, CancellationToken ct)
    {
        var spans = await membership.GetMembershipSpansAsync([accountId], now, ct);
        return spans.TryGetValue(accountId, out var list) && list.Any(s => s.StartsAt <= now && s.EndsAt > now);
    }

    private Task<Season?> CurrentSeasonAsync(CancellationToken ct) =>
        db.Seasons.AsNoTracking().Where(s => Live.Contains(s.Status)).OrderByDescending(s => s.StartsOn).FirstOrDefaultAsync(ct);

    private IQueryable<RequestRow> Query() =>
        from r in db.FamilyRequests.AsNoTracking()
        join s in db.Seasons.AsNoTracking() on r.EffectiveSeasonId equals s.Id into seasons
        from s in seasons.DefaultIfEmpty()
        select new RequestRow { Request = r, SeasonName = s == null ? null : s.Name };

    private static FamilyRequestItem Item(FamilyRequest r, string? seasonName, IReadOnlyDictionary<Guid, PersonSummary> people)
    {
        var person = people.GetValueOrDefault(r.AccountId);
        var by = r.RequestedBy is { } id && id != r.AccountId ? people.GetValueOrDefault(id) : null;
        return new FamilyRequestItem(
            r.Id,
            r.AccountId,
            person is null ? "Cuenta eliminada" : $"{person.FirstName} {person.LastName}".Trim(),
            person?.WcaId,
            r.Kind,
            r.Status,
            r.Comment,
            r.CreatedAt,
            by is null ? null : $"{by.FirstName} {by.LastName}".Trim(),
            r.ResolvedAt,
            seasonName,
            r.Reason);
    }

    private static MyFamilyRequest Mine(FamilyRequest r, string? seasonName) =>
        new(r.Kind, r.Status, r.Comment, r.CreatedAt, r.ResolvedAt, seasonName, r.Reason);

    /// <summary>"Solicitud de Familiares resuelta": to the member with their own access and to their guardians.</summary>
    private async Task NotifyAsync(FamilyRequest request, string? seasonName, CancellationToken ct)
    {
        if (await identity.GetMailInfoAsync(request.AccountId, ct) is not { } info)
        {
            return;
        }

        var to = new List<string>();
        foreach (var address in (info.HasOwnAccess ? new[] { info.Email } : []).Concat(info.GuardianEmails ?? []))
        {
            if (!string.IsNullOrWhiteSpace(address) && !to.Contains(address.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                to.Add(address.Trim());
            }
        }

        if (to.Count == 0)
        {
            return;
        }

        var approved = request.Status == FamilyRequestStatus.Approved;
        await email.EnqueueAsync(
            new TemplatedEmail(
                "league/family-request-resolved",
                to,
                approved ? "Solicitud de la División Familiares aprobada" : "Solicitud de la División Familiares rechazada",
                new Dictionary<string, object?>
                {
                    ["first_name"] = info.FirstName,
                    ["approved"] = approved,
                    ["join"] = request.Kind == FamilyRequestKind.Join,
                    ["season_name"] = seasonName,
                    ["reason"] = request.Reason,
                    ["account_url"] = app.Value.PublicBaseUrl.TrimEnd('/') + "/cuenta?tab=liga",
                },
                request.AccountId,
                "league",
                DeduplicationKey: $"family-request-resolved:{request.Id}"),
            ct);
    }

    private sealed class RequestRow
    {
        public required FamilyRequest Request { get; init; }

        public string? SeasonName { get; init; }
    }
}
