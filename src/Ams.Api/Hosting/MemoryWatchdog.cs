using System.Globalization;
using Microsoft.Extensions.Options;

namespace Ams.Api.Hosting;

internal sealed class MemoryWatchdogOptions
{
    public bool Enabled { get; set; } = true;

    public double ThresholdPercent { get; set; } = 80;

    /// <summary>The usage must stay above the threshold for this long before alerting.</summary>
    public TimeSpan Duration { get; set; } = TimeSpan.FromMinutes(10);

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Minimum time between two alerts.</summary>
    public TimeSpan Throttle { get; set; } = TimeSpan.FromHours(1);
}

internal static class ProcMeminfo
{
    /// <summary>Used memory percentage from <c>/proc/meminfo</c> content: 100 * (1 - MemAvailable / MemTotal). Null if unparsable.</summary>
    public static double? UsedPercent(string content)
    {
        long? total = null;
        long? available = null;
        foreach (var line in content.Split('\n'))
        {
            if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
            {
                total = ParseKb(line);
            }
            else if (line.StartsWith("MemAvailable:", StringComparison.Ordinal))
            {
                available = ParseKb(line);
            }
        }

        return total is > 0 && available is not null ? 100.0 * (1.0 - ((double)available.Value / total.Value)) : null;
    }

    private static long? ParseKb(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var kb) ? kb : null;
    }
}

/// <summary>Pure state machine: alert when usage stays above the threshold for <c>Duration</c>, at most once per <c>Throttle</c>.</summary>
internal sealed class MemoryPressureTracker(MemoryWatchdogOptions options)
{
    private DateTimeOffset? _aboveSince;
    private DateTimeOffset? _lastAlert;

    public bool Observe(double usedPercent, DateTimeOffset now)
    {
        if (usedPercent <= options.ThresholdPercent)
        {
            _aboveSince = null;
            return false;
        }

        _aboveSince ??= now;
        if (now - _aboveSince < options.Duration)
        {
            return false;
        }

        if (_lastAlert is { } last && now - last < options.Throttle)
        {
            return false;
        }

        _lastAlert = now;
        return true;
    }
}

/// <summary>Reads <c>/proc/meminfo</c> and mails the board above the threshold (Q-005). Does nothing outside Linux.</summary>
internal sealed partial class MemoryWatchdog(
    IOptions<AlertsOptions> options,
    BoardAlertMailer mailer,
    TimeProvider time,
    ILogger<MemoryWatchdog> logger) : BackgroundService
{
    private const string MeminfoPath = "/proc/meminfo";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value.Memory;
        if (!settings.Enabled || !OperatingSystem.IsLinux() || !File.Exists(MeminfoPath))
        {
            LogDisabled();
            return;
        }

        var tracker = new MemoryPressureTracker(settings);
        using var timer = new PeriodicTimer(settings.PollInterval, time);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            var used = ProcMeminfo.UsedPercent(await File.ReadAllTextAsync(MeminfoPath, stoppingToken));
            if (used is { } percent && tracker.Observe(percent, time.GetUtcNow()))
            {
                await mailer.SendAsync(
                    "High memory usage",
                    $"Memory usage is {percent:0}% (threshold {settings.ThresholdPercent:0}%) for more than {settings.Duration.TotalMinutes:0} min.",
                    stoppingToken);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "MemoryWatchdog disabled (not Linux, no /proc/meminfo, or Alerts:Memory:Enabled=false)")]
    private partial void LogDisabled();
}
