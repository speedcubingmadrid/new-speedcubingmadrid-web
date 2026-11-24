using System.Collections.Concurrent;
using Ams.Competitions.Contracts;
using Ams.Competitions.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Ams.Competitions.Application;

internal enum CompetitionScope
{
    Madrid,
    Spain,
}

/// <summary>Process-wide response cache (5 minutes); the sync empties it so fresh data shows up right away.</summary>
internal sealed class UpcomingCompetitionsCache(TimeProvider time)
{
    public static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<CompetitionScope, (DateTimeOffset ExpiresAt, UpcomingCompetitionsResponse Value)> _entries = new();

    public bool TryGet(CompetitionScope scope, out UpcomingCompetitionsResponse value)
    {
        if (_entries.TryGetValue(scope, out var entry) && entry.ExpiresAt > time.GetUtcNow())
        {
            value = entry.Value;
            return true;
        }

        value = null!;
        return false;
    }

    public void Set(CompetitionScope scope, UpcomingCompetitionsResponse value) =>
        _entries[scope] = (time.GetUtcNow().Add(Ttl), value);

    public void Invalidate() => _entries.Clear();
}

/// <summary>Reads upcoming competitions from the database only: not cancelled, not finished, ordered by start date.</summary>
internal sealed class UpcomingCompetitionsQuery(CompetitionsDbContext db, UpcomingCompetitionsCache cache, TimeProvider time)
{
    public static bool TryParseScope(string? text, out CompetitionScope scope)
    {
        scope = CompetitionScope.Madrid;
        if (text is null || string.Equals(text, "madrid", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(text, "spain", StringComparison.OrdinalIgnoreCase))
        {
            scope = CompetitionScope.Spain;
            return true;
        }

        return false;
    }

    public async Task<UpcomingCompetitionsResponse> GetAsync(CompetitionScope scope, CancellationToken cancellationToken)
    {
        if (cache.TryGet(scope, out var cached))
        {
            return cached;
        }

        var today = MadridClock.Today(time);
        var query = db.Competitions.AsNoTracking().Where(c => c.CancelledAt == null && c.EndDate >= today);
        if (scope == CompetitionScope.Madrid)
        {
            query = query.Where(c => c.IsMadrid);
        }

        var rows = await query
            .OrderBy(c => c.StartDate).ThenBy(c => c.EndDate).ThenBy(c => c.Name).ThenBy(c => c.Id)
            .ToListAsync(cancellationToken);
        var lastSynced = await db.Competitions.MaxAsync(c => (DateTimeOffset?)c.LastSyncedAt, cancellationToken);

        var response = new UpcomingCompetitionsResponse(
            scope == CompetitionScope.Madrid ? "madrid" : "spain",
            lastSynced,
            rows.Select(c => new CompetitionDto(c.Id, c.Name, c.City, c.StartDate, c.EndDate, c.PublicUrl, c.IsMadrid)).ToList());
        cache.Set(scope, response);
        return response;
    }
}
