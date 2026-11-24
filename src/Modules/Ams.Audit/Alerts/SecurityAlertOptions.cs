namespace Ams.Audit.Alerts;

/// <summary>Configuration section <c>Security</c>.</summary>
internal sealed class SecurityAlertOptions
{
    public const string SectionName = "Security";

    /// <summary>
    /// Recipient of security alerts (<c>Security:AlertEmail</c>); falls back to <c>Membership:BoardEmail</c>, then
    /// <c>Alerts:BoardEmail</c>. Empty: alerts are only logged (counts, never contents).
    /// </summary>
    public string AlertEmail { get; set; } = string.Empty;

    /// <summary>Failed sign-ins (since the last processed audit row) that count as a spike.</summary>
    public int FailedLoginThreshold { get; set; } = 10;

    /// <summary>Minimum time between two digests; events that happen meanwhile are added to the next one.</summary>
    public TimeSpan QuietPeriod { get; set; } = TimeSpan.FromMinutes(30);

    /// <summary>First run only: how far back to look for rows (older history is never alerted).</summary>
    public TimeSpan InitialLookback { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Most rows handled per run; the rest wait for the next run.</summary>
    public int MaxRowsPerRun { get; set; } = 1000;

    /// <summary>Most detail lines per category in a digest.</summary>
    public int MaxLinesPerCategory { get; set; } = 15;
}
