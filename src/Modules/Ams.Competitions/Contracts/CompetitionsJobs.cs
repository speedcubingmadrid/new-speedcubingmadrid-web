namespace Ams.Competitions.Contracts;

/// <summary>Background job identifiers of the module; the host registers them with Hangfire.</summary>
public static class CompetitionsJobs
{
    public const string SyncJobId = "sync-competitions";

    /// <summary>Every day at 01:15 (evaluated in the Europe/Madrid time zone by the host).</summary>
    public const string SyncCron = "15 1 * * *";
}
