using System.Globalization;
using System.Text;
using Ams.Identity.Contracts;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.Membership.Status;
using Microsoft.EntityFrameworkCore;

namespace Ams.Membership.Admin;

/// <summary>
/// Read model of the member list, the dashboard and the export (Q-002: Membership and Identity are separate schemas, so the
/// list is assembled in memory: membership facts for every account that ever had a period, then names from Identity).
/// Fine for the expected size (a few thousand members); measured in the integration tests.
/// </summary>
internal sealed class MemberDirectory(MembershipDbContext db, IIdentityApi identity, TimeProvider time)
{
    public static readonly string[] Origins = [BillingValues.SourceStripe, BillingValues.SourceManual, "migrated"];

    /// <summary>Wire names of the states a member list can be filtered by.</summary>
    public static readonly string[] States = ["member", "scheduled_cancellation", "payment_pending", "expired"];

    /// <summary>Membership facts of every account that ever had a period.</summary>
    public async Task<IReadOnlyList<MemberRow>> LoadRowsAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var periods = (await db.Periods.AsNoTracking()
                .Select(p => new { p.AccountId, p.StartsAt, p.EndsAt, p.Cause })
                .ToListAsync(ct))
            .GroupBy(p => p.AccountId)
            .ToDictionary(g => g.Key, g => g.ToList());
        var subscriptions = (await db.Subscriptions.AsNoTracking()
                .Select(s => new { s.AccountId, s.Status, s.CancelAtPeriodEnd, s.CreatedAt })
                .ToListAsync(ct))
            .GroupBy(s => s.AccountId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.CreatedAt).First());
        var members = await db.Members.AsNoTracking()
            .Select(m => new { m.AccountId, m.HistoricalSince, m.Level })
            .ToDictionaryAsync(m => m.AccountId, ct);

        var rows = new List<MemberRow>(periods.Count);
        foreach (var (accountId, list) in periods)
        {
            subscriptions.TryGetValue(accountId, out var sub);
            var facts = new MembershipFacts(
                [.. list.Select(p => new PeriodSpan(p.StartsAt, p.EndsAt))],
                sub is null ? null : new SubscriptionFacts(sub.Status, sub.CancelAtPeriodEnd),
                null);
            var state = MembershipStateCalculator.Calculate(facts, now);
            var first = list.Min(p => p.StartsAt);
            var lastEnd = list.Max(p => p.EndsAt);
            var current = list.Where(p => p.StartsAt <= now && now < p.EndsAt).OrderByDescending(p => p.EndsAt).FirstOrDefault()
                ?? list.OrderByDescending(p => p.EndsAt).First();
            members.TryGetValue(accountId, out var member);
            var renews = state.IsMember() && sub is { Status: "active" or "trialing", CancelAtPeriodEnd: false };
            rows.Add(new MemberRow(
                accountId,
                state,
                member?.HistoricalSince ?? MadridTime.DateOf(first),
                MadridTime.DateOf(lastEnd),
                MadridTime.DateOf(current.StartsAt),
                renews,
                OriginOf(sub is not null, list.Select(p => p.Cause)),
                member?.Level,
                first,
                lastEnd));
        }

        return rows;
    }

    /// <summary>Stripe when there is (or was) a subscription; otherwise how the periods started (manual / migrated).</summary>
    internal static string OriginOf(bool hasSubscription, IEnumerable<string> causes)
    {
        if (hasSubscription)
        {
            return BillingValues.SourceStripe;
        }

        var all = causes.ToList();
        if (all.Contains(BillingValues.CauseManual))
        {
            return BillingValues.SourceManual;
        }

        return all.Contains(BillingValues.CauseMigrated) ? "migrated" : BillingValues.SourceStripe;
    }

    /// <summary>Rows that pass the membership-side filters, joined with the identity data and filtered by the rest, sorted by last name then first name.</summary>
    public async Task<IReadOnlyList<(MemberRow Row, PersonSummary Person)>> QueryAsync(MemberFilter filter, CancellationToken ct)
    {
        IEnumerable<MemberRow> rows = await LoadRowsAsync(ct);
        if (filter.State is { } state)
        {
            rows = rows.Where(r => StatusEndpoints.StateName(r.State) == state);
        }

        if (filter.Origin is { } origin)
        {
            rows = rows.Where(r => r.Origin == origin);
        }

        if (filter.JoinedFrom is { } from)
        {
            rows = rows.Where(r => r.MemberSince >= from);
        }

        if (filter.JoinedTo is { } to)
        {
            rows = rows.Where(r => r.MemberSince <= to);
        }

        var candidates = rows.ToList();
        var people = await identity.GetPeopleAsync([.. candidates.Select(r => r.AccountId)], ct);
        var query = Fold(filter.Q);
        var result = new List<(MemberRow Row, PersonSummary Person)>(candidates.Count);
        foreach (var row in candidates)
        {
            if (!people.TryGetValue(row.AccountId, out var person))
            {
                continue; // deleted account: nothing to show
            }

            if (filter.Minor is { } minor && (person.Age?.IsMinor ?? false) != minor)
            {
                continue;
            }

            if (query.Length > 0 && !Matches(person, query))
            {
                continue;
            }

            result.Add((row, person));
        }

        var culture = CultureInfo.GetCultureInfo("es-ES").CompareInfo;
        result.Sort((a, b) =>
        {
            var c = culture.Compare(a.Person.LastName, b.Person.LastName, CompareOptions.IgnoreCase);
            return c != 0 ? c : culture.Compare(a.Person.FirstName, b.Person.FirstName, CompareOptions.IgnoreCase);
        });
        return result;
    }

    public async Task<DashboardResponse> DashboardAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var since = now.AddDays(-30);
        var rows = await LoadRowsAsync(ct);
        var active = rows.Where(r => r.State.IsMember()).ToList();
        var joined = rows.Count(r => r.FirstStart >= since && r.FirstStart <= now);
        var ended = await db.Periods.AsNoTracking()
            .Where(p => p.EndCause != null && p.ClosedAt >= since)
            .Select(p => p.AccountId)
            .Distinct()
            .CountAsync(ct);

        var people = await identity.GetPeopleAsync([.. active.Select(r => r.AccountId)], ct);
        var minors = active.Count(r => people.TryGetValue(r.AccountId, out var p) && p.Age?.IsMinor == true);
        return new DashboardResponse(
            active.Count,
            active.Count(r => r.State == MembershipState.ScheduledCancellation),
            active.Count(r => r.State == MembershipState.PaymentPending),
            joined,
            ended,
            minors,
            await db.DeletionRequests.AsNoTracking().CountAsync(r => r.Status == DeletionRequestValues.StatusOpen, ct));
    }

    /// <summary>Lower case, no diacritics.</summary>
    internal static string Fold(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        foreach (var ch in text.Trim().Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                builder.Append(char.ToLowerInvariant(ch));
            }
        }

        return builder.ToString();
    }

    private static bool Matches(PersonSummary person, string query) =>
        Fold(person.FirstName + " " + person.LastName).Contains(query, StringComparison.Ordinal)
        || Fold(person.LastName + " " + person.FirstName).Contains(query, StringComparison.Ordinal)
        || Fold(person.Username).Contains(query, StringComparison.Ordinal)
        || Fold(person.Email).Contains(query, StringComparison.Ordinal)
        || (person.WcaId is not null && Fold(person.WcaId).Contains(query, StringComparison.Ordinal));
}
