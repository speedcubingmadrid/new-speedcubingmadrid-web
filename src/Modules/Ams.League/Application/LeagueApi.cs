using Ams.League.Contracts;

namespace Ams.League.Application;

internal sealed class LeagueApi(SeasonScoringService scoring, LeagueJobService jobs) : ILeagueApi
{
    public async Task<bool> ProcessCompetitionAsync(Guid seasonId, string competitionId, bool refresh, CancellationToken cancellationToken) =>
        (await scoring.ProcessCompetitionAsync(seasonId, competitionId, refresh, cancellationToken)).IsSuccess;

    public Task RunJobAsync(Guid jobId, CancellationToken cancellationToken) => jobs.RunAsync(jobId, cancellationToken);
}
