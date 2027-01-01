using Ams.Competitions.Contracts;

namespace Ams.Competitions.Application;

/// <summary>The module's public surface, split over the sync (upcoming competitions) and the results service (League).</summary>
internal sealed class CompetitionsApi(CompetitionSyncService sync, CompetitionResultsService results) : ICompetitionsApi
{
    public Task SyncAsync(CancellationToken cancellationToken) => sync.SyncAsync(cancellationToken);

    public Task<DateOnly?> LastMadridCompetitionEndAsync(DateOnly today, CancellationToken cancellationToken) =>
        sync.LastMadridCompetitionEndAsync(today, cancellationToken);

    public Task<CompetitionInfo?> GetCompetitionAsync(string id, bool fetchIfUnknown, CancellationToken cancellationToken) =>
        results.GetCompetitionAsync(id, fetchIfUnknown, cancellationToken);

    public Task<IReadOnlyList<CompetitionInfo>> ListAsync(DateOnly startFrom, DateOnly startTo, bool madridOnly, CancellationToken cancellationToken) =>
        results.ListAsync(startFrom, startTo, madridOnly, cancellationToken);

    public Task<CompetitionResults?> GetResultsAsync(string id, bool refresh, CancellationToken cancellationToken) =>
        results.GetResultsAsync(id, refresh, cancellationToken);
}
