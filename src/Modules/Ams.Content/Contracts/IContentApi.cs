namespace Ams.Content.Contracts;

/// <summary>Public surface of the Content module (queries/commands other modules may call). Empty until a consumer needs it.</summary>
#pragma warning disable CA1040 // Intentionally empty placeholder (D-004).
public interface IContentApi;
#pragma warning restore CA1040

/// <summary>Recurring jobs of the Content module (registered by the host's Hangfire setup).</summary>
public interface IContentJobs
{
    /// <summary><c>sync-galleries</c>: reads the Drive folder of every gallery and brings its photos up to date.</summary>
    Task SyncGalleriesAsync(CancellationToken cancellationToken);
}

/// <summary>Ids and schedules of the Content jobs.</summary>
public static class ContentJobs
{
    public const string GallerySyncJobId = "sync-galleries";

    /// <summary>Every day at 03:00 (Europe/Madrid), as the spec says: never on demand from the web or the panel.</summary>
    public const string GallerySyncCron = "0 3 * * *";
}
