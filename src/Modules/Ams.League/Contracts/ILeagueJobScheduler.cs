namespace Ams.League.Contracts;

/// <summary>
/// Runs a league job (league.jobs row) in the background. The host implements it with Hangfire's single-worker
/// <c>heavy</c> queue; without Hangfire (tests, local runs with it off) the module runs it on a thread-pool task.
/// </summary>
public interface ILeagueJobScheduler
{
    void Enqueue(Guid jobId);
}
