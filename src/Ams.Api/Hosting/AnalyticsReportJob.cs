using System.Text.Json;
using Ams.Messaging.Contracts;
using Microsoft.Extensions.Options;

namespace Ams.Api.Hosting;

/// <summary>Bound from <c>Analytics</c> (docs/technical/analytics.md).</summary>
public sealed class AnalyticsOptions
{
    public const string SectionName = "Analytics";

    /// <summary>Master switch. Off by default: the weekly host timer (<c>deploy/scripts/analytics-report.sh</c>) must exist first.</summary>
    public bool Enabled { get; set; }

    /// <summary>Directory (mounted read-only) where the host script writes <c>summary.json</c> and <c>report.html</c>.</summary>
    public string ReportDir { get; set; } = string.Empty;

    /// <summary>Recipient of the weekly summary (the board's web notifications address). Empty = nothing is mailed.</summary>
    public string BoardEmail { get; set; } = string.Empty;

    /// <summary>Optional link to the HTML report if it is published somewhere the board can open. Empty = the mail says it is on the server.</summary>
    public string ReportUrl { get; set; } = string.Empty;

    /// <summary>A summary file older than this is considered stale (the timer did not run) and is not mailed.</summary>
    public int MaxAgeDays { get; set; } = 8;
}

/// <summary>The numbers of the weekly mail, taken from the GoAccess JSON (<c>summary.json</c>).</summary>
internal sealed record AnalyticsSummary(
    string GeneratedAt,
    string PeriodStart,
    string PeriodEnd,
    long UniqueVisitors,
    long TotalRequests,
    IReadOnlyList<(string Name, long Hits)> TopPages,
    IReadOnlyList<(string Name, long Hits)> TopReferrers)
{
    private static readonly string[] NonPagePrefixes = ["/api", "/admin", "/health", "/webhooks", "/openapi", "/_"];

    /// <summary>Parses a GoAccess <c>--output json</c> file; null when it is not one (missing <c>general</c> block).</summary>
    public static AnalyticsSummary? Parse(string json, int top = 5)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("general", out var general) || general.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var generated = Text(general, "date_time");
            if (generated.Length == 0)
            {
                return null;
            }

            return new AnalyticsSummary(
                generated,
                Text(general, "start_date"),
                Text(general, "end_date"),
                Number(general, "unique_visitors"),
                Number(general, "valid_requests"),
                TopOf(root, "requests", top, path => !NonPagePrefixes.Any(p => path.StartsWith(p, StringComparison.Ordinal))),
                TopOf(root, "referring_sites", top, site => !string.IsNullOrWhiteSpace(site) && site != "-"));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? string.Empty : string.Empty;

    private static long Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : 0;

    private static List<(string Name, long Hits)> TopOf(JsonElement root, string panel, int top, Func<string, bool> keep)
    {
        var rows = new List<(string Name, long Hits)>();
        if (root.TryGetProperty(panel, out var p) && p.ValueKind == JsonValueKind.Object
            && p.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var row in data.EnumerateArray())
            {
                var name = Text(row, "data");
                if (name.Length > 0 && keep(name)
                    && row.TryGetProperty("hits", out var hits) && hits.ValueKind == JsonValueKind.Object
                    && hits.TryGetProperty("count", out var count) && count.ValueKind == JsonValueKind.Number && count.TryGetInt64(out var n))
                {
                    rows.Add((name, n));
                }
            }
        }

        // Aggregate duplicates (the same path with several methods/protocols) and keep the busiest.
        return rows.GroupBy(r => r.Name, StringComparer.Ordinal)
            .Select(g => (Name: g.Key, Hits: g.Sum(r => r.Hits)))
            .OrderByDescending(r => r.Hits).ThenBy(r => r.Name, StringComparer.Ordinal)
            .Take(top)
            .ToList();
    }
}

/// <summary>
/// Weekly Hangfire job (<c>analytics-report</c>, Monday 09:00 Madrid): reads the GoAccess summary the host timer left in
/// <c>Analytics:ReportDir</c> and mails a short Spanish summary to <c>Analytics:BoardEmail</c> through <see cref="IEmailService"/>
/// (mails carry no attachments). Lives in the host, not in a module: it only combines a host file with Messaging.
/// Does nothing (and logs why) when disabled, unconfigured, stale or already mailed (deduplication key = generation time).
/// </summary>
public sealed partial class AnalyticsReportJob
{
    public const string JobId = "analytics-report";
    public const string Cron = "0 9 * * 1";
    public const string SummaryFileName = "summary.json";

    private readonly AnalyticsOptions options;
    private readonly IEmailService email;
    private readonly TimeProvider time;
    private readonly ILogger<AnalyticsReportJob> logger;

    public AnalyticsReportJob(IOptions<AnalyticsOptions> options, IEmailService email, TimeProvider time, ILogger<AnalyticsReportJob> logger)
    {
        this.options = options.Value;
        this.email = email;
        this.time = time;
        this.logger = logger;
    }

    /// <returns><c>true</c> when a mail was queued.</returns>
    public async Task<bool> RunAsync(CancellationToken cancellationToken)
    {
        if (!options.Enabled)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(options.BoardEmail) || string.IsNullOrWhiteSpace(options.ReportDir))
        {
            LogSkipped("Analytics:BoardEmail or Analytics:ReportDir is not configured");
            return false;
        }

        var path = Path.Combine(options.ReportDir, SummaryFileName);
        string json;
        try
        {
            if (!File.Exists(path))
            {
                LogSkipped("no summary file (the weekly timer has not run)");
                return false;
            }

            var written = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
            if (time.GetUtcNow() - written > TimeSpan.FromDays(options.MaxAgeDays))
            {
                LogSkipped("the summary file is stale");
                return false;
            }

            json = await File.ReadAllTextAsync(path, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogSkipped("the summary file cannot be read: " + ex.GetType().Name);
            return false;
        }

        var summary = AnalyticsSummary.Parse(json);
        if (summary is null)
        {
            LogSkipped("the summary file is not a GoAccess JSON report");
            return false;
        }

        var model = new Dictionary<string, object?>
        {
            ["period_start"] = summary.PeriodStart,
            ["period_end"] = summary.PeriodEnd,
            ["unique_visitors"] = summary.UniqueVisitors,
            ["total_requests"] = summary.TotalRequests,
            ["top_pages"] = summary.TopPages.Select(p => new Dictionary<string, object?> { ["path"] = p.Name, ["hits"] = p.Hits }).ToList(),
            ["top_referrers"] = summary.TopReferrers.Select(r => new Dictionary<string, object?> { ["site"] = r.Name, ["hits"] = r.Hits }).ToList(),
            ["report_url"] = string.IsNullOrWhiteSpace(options.ReportUrl) ? null : options.ReportUrl,
        };
        return await email.EnqueueAsync(
            new TemplatedEmail(
                "system/analytics-report",
                [options.BoardEmail],
                "Resumen semanal de visitas de la web",
                model,
                Category: "system",
                DeduplicationKey: "analytics-report:" + summary.GeneratedAt.Replace(' ', '_')),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Analytics report not mailed: {Reason}")]
    private partial void LogSkipped(string reason);
}
