using Ams.League.Contracts;
using Hangfire;
using Hangfire.States;

namespace Ams.Api.Hosting;

/// <summary>League board actions on Hangfire's single-worker <c>heavy</c> queue, so they never run two at a time.</summary>
internal sealed class HangfireLeagueJobScheduler(IBackgroundJobClient jobs) : ILeagueJobScheduler
{
    public void Enqueue(Guid jobId) =>
        jobs.Create<ILeagueApi>(api => api.RunJobAsync(jobId, CancellationToken.None), new EnqueuedState(HangfireSetup.HeavyQueue));
}
