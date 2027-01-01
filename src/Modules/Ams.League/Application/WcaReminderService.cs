using Ams.Competitions.Contracts;
using Ams.Identity.Contracts;
using Ams.League.Domain;
using Ams.League.Infrastructure;
using Ams.Membership.Contracts;
using Ams.Messaging.Contracts;
using Ams.SharedKernel.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Span = Ams.League.Domain.MembershipSpan;

namespace Ams.League.Application;

/// <summary>A member without a WCA ID in the panel list.</summary>
internal sealed record UnlinkedMember(Guid AccountId, string Name, string Username, bool WcaAccountLinked, DateTimeOffset? LastReminderAt);

/// <summary>A pending "¿Eres tú?" match in the panel list.</summary>
internal sealed record WcaMatchItem(
    Guid Id,
    Guid AccountId,
    string Name,
    string WcaId,
    string WcaName,
    string CompetitionId,
    string? CompetitionName,
    DateTimeOffset CreatedAt);

/// <summary>Panel "Socios sin WCA": members without a WCA account, members waiting for their WCA ID, pending matches.</summary>
internal sealed record UnlinkedMembersView(
    IReadOnlyList<UnlinkedMember> WithoutWcaAccount,
    IReadOnlyList<UnlinkedMember> WaitingWcaId,
    IReadOnlyList<WcaMatchItem> Matches);

/// <summary>Reminders sent from the panel; <c>Skipped</c>: reminded in the last day.</summary>
internal sealed record RemindersSent(int Sent, int Skipped);

/// <summary>What one night did for members without a WCA ID.</summary>
internal sealed record WcaNightSummary(int Competitions, int Reminded, int Matches);

/// <summary>
/// Members without a WCA ID (functional spec "Socios que aún no tienen WCA ID", PR 5b, D-087). The WCA assigns the ID with the
/// results of a first competition, so after every Madrid competition:
/// <list type="bullet">
/// <item>3 days after its end, members without a WCA account linked get "Vincula tu cuenta de la WCA" (for minors, their
/// guardians). Members whose WCA account is linked are left alone: <c>wca-id-check</c> picks their ID up.</item>
/// <item>Once its results are published, its new WCA IDs (the competition's year, not linked to any account) are compared with
/// the names of those members (<see cref="NameMatching"/>); a match gets "¿Eres tú?", asking to link it in Mi cuenta. Nothing
/// is ever linked by the name alone.</item>
/// </list>
/// The board sees the same people in the panel and can send the reminder by hand.
/// </summary>
internal sealed partial class WcaReminderService(
    LeagueDbContext db,
    ICompetitionsApi competitions,
    IIdentityApi identity,
    IMembershipApi membership,
    PersonRanksProvider ranks,
    IEmailService email,
    IOptions<AppOptions> app,
    TimeProvider time,
    ILogger<WcaReminderService> logger)
{
    /// <summary>Days after a competition's last day before the reminder goes out ("unos días después").</summary>
    public const int ReminderDelayDays = 3;

    /// <summary>Competitions that ended longer ago than this are no longer reminded about (e.g. on the first deployment).</summary>
    public const int ReminderWindowDays = 10;

    /// <summary>Days after a competition's last day during which its results are awaited for the name matches.</summary>
    public const int MatchWindowDays = 30;

    /// <summary>New WCA IDs of one competition looked up at most (1 WCA request per second each).</summary>
    public const int MaxNewIdsPerCompetition = 200;

    /// <summary>Someone reminded less than this ago is skipped, by the panel and by a second competition.</summary>
    public static readonly TimeSpan Cooldown = TimeSpan.FromDays(1);

    public async Task<UnlinkedMembersView> ListAsync(CancellationToken ct)
    {
        var withoutId = await identity.GetAccountsWithoutWcaIdAsync(ct);
        var members = await MembersAsync(withoutId, ct);
        var matches = await db.WcaMatches.AsNoTracking()
            .Where(m => m.Status == WcaMatchStatus.Pending)
            .OrderByDescending(m => m.CreatedAt)
            .ToListAsync(ct);
        matches = matches.Where(m => withoutId.ContainsKey(m.AccountId)).ToList();
        var ids = members.Keys.Concat(matches.Select(m => m.AccountId)).Distinct().ToList();
        var people = await identity.GetPeopleAsync(ids, ct);
        var last = await db.WcaReminders.AsNoTracking()
            .Where(r => ids.Contains(r.AccountId))
            .GroupBy(r => r.AccountId)
            .Select(g => new { g.Key, At = g.Max(r => r.SentAt) })
            .ToDictionaryAsync(x => x.Key, x => (DateTimeOffset?)x.At, ct);
        var names = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var id in matches.Select(m => m.CompetitionId).Distinct())
        {
            names[id] = (await competitions.GetCompetitionAsync(id, fetchIfUnknown: false, ct))?.Name;
        }

        var list = members
            .Where(kv => people.ContainsKey(kv.Key))
            .Select(kv => new UnlinkedMember(
                kv.Key,
                Name(people[kv.Key]),
                people[kv.Key].Username,
                kv.Value,
                last.GetValueOrDefault(kv.Key)))
            .OrderBy(m => m.Name, StringComparer.CurrentCulture)
            .ToList();
        return new UnlinkedMembersView(
            list.Where(m => !m.WcaAccountLinked).ToList(),
            list.Where(m => m.WcaAccountLinked).ToList(),
            matches
                .Where(m => people.ContainsKey(m.AccountId))
                .Select(m => new WcaMatchItem(m.Id, m.AccountId, Name(people[m.AccountId]), m.WcaId, m.WcaName, m.CompetitionId, names[m.CompetitionId], m.CreatedAt))
                .ToList());
    }

    /// <summary>
    /// The board's "Enviar recordatorio": to the given members (or all) without a WCA ID and without a WCA account linked,
    /// skipping those reminded in the last day.
    /// </summary>
    public async Task<RemindersSent> SendAsync(IReadOnlyCollection<Guid>? accountIds, Guid? by, CancellationToken ct)
    {
        var members = await MembersAsync(await identity.GetAccountsWithoutWcaIdAsync(ct), ct);
        var targets = members
            .Where(kv => !kv.Value && (accountIds is null || accountIds.Contains(kv.Key)))
            .Select(kv => kv.Key)
            .ToList();
        var (sent, skipped) = await RemindAsync(targets, competition: null, by, ct);
        return new RemindersSent(sent, skipped);
    }

    /// <summary>Takes a "¿Eres tú?" match off the panel list (it is never mailed again).</summary>
    public async Task<bool> DismissAsync(Guid matchId, Guid? by, CancellationToken ct) =>
        await db.WcaMatches
            .Where(m => m.Id == matchId && m.Status == WcaMatchStatus.Pending)
            .ExecuteUpdateAsync(s => s
                .SetProperty(m => m.Status, WcaMatchStatus.Dismissed)
                .SetProperty(m => m.DismissedAt, time.GetUtcNow())
                .SetProperty(m => m.DismissedBy, by), ct) > 0;

    /// <summary>Part of <c>league-nightly</c>: reminders and name matches of the recent Madrid competitions.</summary>
    public async Task<WcaNightSummary> RunNightlyAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var today = MadridTime.DateOf(now);

        // Matches of people who have a WCA ID now are settled (linked, or another ID): they go.
        var linked = await identity.GetWcaIdsAsync(ct);
        var linkedAccounts = linked.Keys.ToList();
        await db.WcaMatches.Where(m => linkedAccounts.Contains(m.AccountId)).ExecuteDeleteAsync(ct);

        var recent = (await competitions.ListAsync(today.AddDays(-(MatchWindowDays + 7)), today, madridOnly: true, ct))
            .Where(c => !c.IsCancelled && c.EndDate <= today.AddDays(-ReminderDelayDays))
            .OrderByDescending(c => c.EndDate) // the reminder of the day names the latest competition
            .ToList();
        if (recent.Count == 0)
        {
            return new WcaNightSummary(0, 0, 0);
        }

        var ids = recent.Select(c => c.Id).ToList();
        var done = await db.CompetitionReminders.Where(r => ids.Contains(r.CompetitionId)).ToDictionaryAsync(r => r.CompetitionId, ct);
        var todo = recent
            .Where(c => !done.TryGetValue(c.Id, out var r) || r.RemindedAt is null || r.MatchedAt is null)
            .ToList();
        if (todo.Count == 0)
        {
            return new WcaNightSummary(0, 0, 0);
        }

        var members = await MembersAsync(await identity.GetAccountsWithoutWcaIdAsync(ct), ct);
        var unlinked = members.Where(kv => !kv.Value).Select(kv => kv.Key).ToList();
        int reminded = 0, matched = 0;
        foreach (var competition in todo)
        {
            if (!done.TryGetValue(competition.Id, out var row))
            {
                row = new CompetitionReminder { CompetitionId = competition.Id };
                db.CompetitionReminders.Add(row);
                done[competition.Id] = row;
            }

            if (row.RemindedAt is null)
            {
                if (competition.EndDate >= today.AddDays(-ReminderWindowDays))
                {
                    reminded += (await RemindAsync(unlinked, competition, by: null, ct)).Sent;
                }

                row.RemindedAt = now;
            }

            if (row.MatchedAt is null)
            {
                var outcome = await MatchAsync(competition, unlinked, linked.Values.ToHashSet(StringComparer.Ordinal), ct);
                matched += outcome ?? 0;
                if (outcome is not null || competition.EndDate < today.AddDays(-MatchWindowDays))
                {
                    row.MatchedAt = now;
                }
            }

            await db.SaveChangesAsync(ct);
        }

        return new WcaNightSummary(todo.Count, reminded, matched);
    }

    /// <summary>
    /// "¿Eres tú?" for one competition. Null when its results are not published yet or the WCA did not answer (tried again
    /// the next night); otherwise the number of new matches mailed.
    /// </summary>
    private async Task<int?> MatchAsync(CompetitionInfo competition, List<Guid> unlinked, HashSet<string> linkedIds, CancellationToken ct)
    {
        try
        {
            var results = await competitions.GetResultsAsync(competition.Id, refresh: false, ct);
            if (results is null)
            {
                return null;
            }

            if (unlinked.Count == 0)
            {
                return 0;
            }

            var year = competition.StartDate.Year.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var newIds = results.Rounds
                .SelectMany(r => r.Places)
                .Select(p => p.WcaId)
                .Distinct(StringComparer.Ordinal)
                .Where(id => id.StartsWith(year, StringComparison.Ordinal) && !linkedIds.Contains(id))
                .Take(MaxNewIdsPerCompetition)
                .ToList();
            if (newIds.Count == 0)
            {
                return 0;
            }

            var names = await ranks.GetAsync(newIds, ct);
            var people = await identity.GetPeopleAsync(unlinked, ct);
            var known = (await db.WcaMatches.AsNoTracking()
                    .Where(m => unlinked.Contains(m.AccountId))
                    .Select(m => new { m.AccountId, m.WcaId })
                    .ToListAsync(ct))
                .Select(m => (m.AccountId, m.WcaId))
                .ToHashSet();
            var now = time.GetUtcNow();
            var mailed = 0;
            foreach (var wcaId in newIds.Where(id => names.TryGetValue(id, out var n) && n.Found))
            {
                var wcaName = names[wcaId].Name;
                foreach (var person in people.Values.Where(p => NameMatching.Matches(p.FirstName, p.LastName, wcaName)))
                {
                    if (!known.Add((person.AccountId, wcaId)))
                    {
                        continue;
                    }

                    var match = new WcaMatch
                    {
                        Id = Guid.CreateVersion7(),
                        AccountId = person.AccountId,
                        WcaId = wcaId,
                        WcaName = wcaName,
                        CompetitionId = competition.Id,
                        CreatedAt = now,
                    };
                    db.WcaMatches.Add(match);
                    await db.SaveChangesAsync(ct);
                    await NotifyMatchAsync(match, competition.Name, ct);
                    mailed++;
                }
            }

            return mailed;
        }
        catch (Exception ex) when (ex is HttpRequestException or TimeoutException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            LogWcaUnavailable(ex, competition.Id);
            return null;
        }
    }

    /// <summary>Sends the reminder to each account not reminded within <see cref="Cooldown"/>; records each one.</summary>
    private async Task<(int Sent, int Skipped)> RemindAsync(List<Guid> accounts, CompetitionInfo? competition, Guid? by, CancellationToken ct)
    {
        if (accounts.Count == 0)
        {
            return (0, 0);
        }

        var now = time.GetUtcNow();
        var since = now - Cooldown;
        var recent = (await db.WcaReminders.AsNoTracking()
                .Where(r => accounts.Contains(r.AccountId) && r.SentAt > since)
                .Select(r => r.AccountId)
                .ToListAsync(ct))
            .ToHashSet();
        int sent = 0, skipped = 0;
        foreach (var accountId in accounts)
        {
            if (recent.Contains(accountId))
            {
                skipped++;
                continue;
            }

            if (await LeagueMail.RecipientsAsync(identity, accountId, ct) is not { } recipients)
            {
                skipped++;
                continue;
            }

            var (firstName, to) = recipients;
            await email.EnqueueAsync(
                new TemplatedEmail(
                    "league/link-wca-reminder",
                    to,
                    "Vincula tu cuenta de la WCA para sumar puntos en la Liga AMS",
                    new Dictionary<string, object?>
                    {
                        ["first_name"] = firstName,
                        ["competition_name"] = competition?.Name,
                        ["account_url"] = Site + "/cuenta?tab=acceso",
                        ["league_url"] = Site + "/liga",
                    },
                    accountId,
                    "league",
                    DeduplicationKey: $"wca-reminder:{accountId}:{competition?.Id ?? MadridTime.DateOf(now).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}"),
                ct);
            db.WcaReminders.Add(new WcaReminder
            {
                Id = Guid.CreateVersion7(),
                AccountId = accountId,
                CompetitionId = competition?.Id,
                SentAt = now,
                SentBy = by,
            });
            sent++;
        }

        await db.SaveChangesAsync(ct);
        if (sent > 0)
        {
            LogReminded(sent, competition?.Id ?? "panel");
        }

        return (sent, skipped);
    }

    private async Task NotifyMatchAsync(WcaMatch match, string competitionName, CancellationToken ct)
    {
        if (await LeagueMail.RecipientsAsync(identity, match.AccountId, ct) is not { } recipients)
        {
            return;
        }

        var (firstName, to) = recipients;
        await email.EnqueueAsync(
            new TemplatedEmail(
                "league/is-it-you",
                to,
                "¿Eres tú? Vincula tu cuenta de la WCA",
                new Dictionary<string, object?>
                {
                    ["first_name"] = firstName,
                    ["competition_name"] = competitionName,
                    ["wca_name"] = match.WcaName,
                    ["wca_id"] = match.WcaId,
                    ["wca_url"] = $"https://www.worldcubeassociation.org/persons/{match.WcaId}",
                    ["account_url"] = Site + "/cuenta?tab=acceso",
                },
                match.AccountId,
                "league",
                DeduplicationKey: $"wca-match:{match.Id}"),
            ct);
    }

    /// <summary>Accounts of the given set (account id → WCA account linked) that are members now (48-hour gap rule).</summary>
    private async Task<Dictionary<Guid, bool>> MembersAsync(IReadOnlyDictionary<Guid, bool> accounts, CancellationToken ct)
    {
        if (accounts.Count == 0)
        {
            return [];
        }

        var now = time.GetUtcNow();
        var spans = await membership.GetMembershipSpansAsync(accounts.Keys.ToList(), now.AddHours(-49), ct);
        return accounts
            .Where(kv => spans.TryGetValue(kv.Key, out var s)
                && Eligibility.Merge(s.Select(x => new Span(x.StartsAt, x.EndsAt))).Any(m => m.Start <= now && m.End > now))
            .ToDictionary(kv => kv.Key, kv => kv.Value);
    }

    private string Site => app.Value.PublicBaseUrl.TrimEnd('/');

    private static string Name(PersonSummary p) => $"{p.FirstName} {p.LastName}".Trim();

    [LoggerMessage(Level = LogLevel.Information, Message = "League: {Count} \"vincula tu cuenta de la WCA\" reminders sent ({Source})")]
    private partial void LogReminded(int count, string source);

    [LoggerMessage(Level = LogLevel.Warning, Message = "League: the WCA did not answer for the new WCA IDs of {CompetitionId}; tried again the next night")]
    private partial void LogWcaUnavailable(Exception ex, string competitionId);
}
