using System.Text.Json;
using Ams.League.Domain;
using Ams.League.Infrastructure;
using Ams.Wca;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.League.Application;

/// <summary>World ranks of a person as stored in the cache and the snapshots.</summary>
internal sealed record StoredRanks(int? Average, int? Single);

/// <summary>A person's WCA name and ranks, from the cache or the WCA.</summary>
internal sealed record PersonRanksView(string WcaId, string Name, bool Found, IReadOnlyDictionary<string, StoredRanks> Ranks)
{
    public PersonRanks ToEngine() => new(WcaId, Ranks.ToDictionary(r => r.Key, r => new EventRanks(r.Value.Average, r.Value.Single), StringComparer.Ordinal));
}

/// <summary>
/// WCA personal ranks with a 6-hour cache (league.person_ranks). Missing or stale entries are fetched one by one (the WCA
/// client keeps 1 request per second); when the WCA fails the whole call fails and nothing is half-computed.
/// </summary>
internal sealed partial class PersonRanksProvider(LeagueDbContext db, IWcaClient wca, TimeProvider time, ILogger<PersonRanksProvider> logger)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(6);

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The WCA profile of one person (Familiares requests in the panel): personal records and competition count.</summary>
    public async Task<(PersonRanksView Ranks, IReadOnlyDictionary<string, WcaEventRecord> Records, int? CompetitionCount)> GetProfileAsync(
        string wcaId, CancellationToken ct)
    {
        var view = (await GetAsync([wcaId], ct, needProfile: true))[wcaId];
        var row = await db.PersonRanks.AsNoTracking().FirstAsync(p => p.WcaId == wcaId, ct);
        var records = JsonSerializer.Deserialize<Dictionary<string, WcaEventRecord>>(row.Records, Json) ?? [];
        return (view, records, row.CompetitionCount);
    }

    public async Task<IReadOnlyDictionary<string, PersonRanksView>> GetAsync(IEnumerable<string> wcaIds, CancellationToken ct, bool needProfile = false)
    {
        ArgumentNullException.ThrowIfNull(wcaIds);
        var ids = wcaIds.Distinct(StringComparer.Ordinal).ToList();
        var now = time.GetUtcNow();
        var cached = await db.PersonRanks.Where(p => ids.Contains(p.WcaId)).ToDictionaryAsync(p => p.WcaId, StringComparer.Ordinal, ct);
        var fetched = 0;
        foreach (var id in ids)
        {
            if (cached.TryGetValue(id, out var row) && now - row.FetchedAt < MaxAge && (!needProfile || row.NotFound || row.CompetitionCount is not null))
            {
                continue;
            }

            var person = await wca.GetPersonRanksAsync(id, ct);
            if (row is null)
            {
                row = new PersonRanksCache { WcaId = id };
                db.PersonRanks.Add(row);
                cached[id] = row;
            }

            row.NotFound = person is null;
            row.Name = person?.Name ?? row.Name;
            row.Ranks = JsonSerializer.Serialize(
                (person?.Ranks ?? new Dictionary<string, WcaEventRanks>())
                    .ToDictionary(r => r.Key, r => new StoredRanks(r.Value.AverageWorldRank, r.Value.SingleWorldRank)),
                Json);
            row.Records = JsonSerializer.Serialize(person?.Records ?? new Dictionary<string, WcaEventRecord>(), Json);
            row.CompetitionCount = person?.CompetitionCount;
            row.FetchedAt = now;
            fetched++;
        }

        if (fetched > 0)
        {
            await db.SaveChangesAsync(ct);
            LogFetched(fetched, ids.Count);
        }

        return cached.Values.ToDictionary(
            r => r.WcaId,
            r => new PersonRanksView(r.WcaId, r.Name, !r.NotFound, Parse(r.Ranks)),
            StringComparer.Ordinal);
    }

    internal static Dictionary<string, StoredRanks> Parse(string json) =>
        JsonSerializer.Deserialize<Dictionary<string, StoredRanks>>(json, Json) ?? [];

    [LoggerMessage(Level = LogLevel.Information, Message = "WCA ranks fetched for {Fetched} of {Requested} people")]
    private partial void LogFetched(int fetched, int requested);
}
