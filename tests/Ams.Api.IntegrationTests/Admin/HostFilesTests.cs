using Ams.Api.Hosting;
using Ams.Messaging.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Api.IntegrationTests.Admin;

/// <summary>Files the host scripts leave for the API: the backup heartbeat (A8) and the GoAccess summary (A10). No database needed.</summary>
public sealed class HostFilesTests : IDisposable
{
    private const string GoAccessJson = """
        {"general": {"start_date": "17/Nov/2026","end_date": "22/Nov/2026","date_time": "2026-11-22 10:23:47 +0000","total_requests": 5234,"valid_requests": 5200,"unique_visitors": 14},
         "requests": {"data": [
           {"hits": {"count": 358}, "method": "GET", "data": "/api/me"},
           {"hits": {"count": 90}, "method": "GET", "data": "/"},
           {"hits": {"count": 10}, "method": "POST", "data": "/"},
           {"hits": {"count": 50}, "method": "GET", "data": "/eventos"},
           {"hits": {"count": 40}, "method": "GET", "data": "/admin/ficha"}]},
         "referring_sites": {"data": [{"hits": {"count": 7}, "data": "www.google.com"}, {"hits": {"count": 9}, "data": "-"}]}}
        """;

    private readonly string dir = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "ams-host-files-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(dir, recursive: true);

    [Theory]
    [InlineData("2026-11-20T04:00:12Z")]
    [InlineData("2026-11-20T04:00:12Z\n")]
    [InlineData("  2026-11-20T04:00:12+00:00 \r\n")]
    public void Heartbeat_is_the_iso_instant_the_backup_script_writes(string content)
    {
        var file = Path.Combine(dir, "backup-last-success");
        File.WriteAllText(file, content);
        Assert.Equal(new DateTimeOffset(2026, 11, 20, 4, 0, 12, TimeSpan.Zero), AdminSystemEndpoints.ReadHeartbeat(file));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Heartbeat_is_null_when_not_configured(string? path) => Assert.Null(AdminSystemEndpoints.ReadHeartbeat(path));

    [Fact]
    public void Heartbeat_is_null_when_the_file_is_missing_or_garbage()
    {
        Assert.Null(AdminSystemEndpoints.ReadHeartbeat(Path.Combine(dir, "nope")));
        var file = Path.Combine(dir, "garbage");
        File.WriteAllText(file, "not a date");
        Assert.Null(AdminSystemEndpoints.ReadHeartbeat(file));
    }

    [Fact]
    public void Summary_parser_keeps_pages_only_and_adds_up_methods()
    {
        var s = AnalyticsSummary.Parse(GoAccessJson);
        Assert.NotNull(s);
        Assert.Equal(14, s.UniqueVisitors);
        Assert.Equal(5200, s.TotalRequests);
        Assert.Equal("17/Nov/2026", s.PeriodStart);
        Assert.Equal([("/", 100L), ("/eventos", 50L)], s.TopPages);
        Assert.Equal([("www.google.com", 7L)], s.TopReferrers);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("{\"general\": {}}")]
    public void Summary_parser_rejects_anything_that_is_not_a_goaccess_report(string json) => Assert.Null(AnalyticsSummary.Parse(json));

    [Fact]
    public async Task Job_mails_the_summary_once_and_skips_when_disabled_missing_or_stale()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 23, 8, 0, 0, TimeSpan.Zero));
        var mail = new RecordingEmailService();
        var options = new AnalyticsOptions { Enabled = false, ReportDir = dir, BoardEmail = "junta@example.org" };
        AnalyticsReportJob Job() => new(Options.Create(options), mail, time, NullLogger<AnalyticsReportJob>.Instance);

        Assert.False(await Job().RunAsync(CancellationToken.None)); // disabled
        options.Enabled = true;
        Assert.False(await Job().RunAsync(CancellationToken.None)); // no file yet

        var file = Path.Combine(dir, AnalyticsReportJob.SummaryFileName);
        File.WriteAllText(file, GoAccessJson);
        File.SetLastWriteTimeUtc(file, time.GetUtcNow().UtcDateTime.AddDays(-9));
        Assert.False(await Job().RunAsync(CancellationToken.None)); // stale

        File.SetLastWriteTimeUtc(file, time.GetUtcNow().UtcDateTime.AddDays(-1));
        Assert.True(await Job().RunAsync(CancellationToken.None));
        var sent = Assert.Single(mail.Sent);
        Assert.Equal("system/analytics-report", sent.Template);
        Assert.Equal(["junta@example.org"], sent.To);
        Assert.Equal(14L, sent.Model["unique_visitors"]);
        Assert.Null(sent.Model["report_url"]);
        Assert.Equal("analytics-report:2026-11-22_10:23:47_+0000", sent.DeduplicationKey);

        Assert.False(await Job().RunAsync(CancellationToken.None)); // same report: deduplicated by the queue
        Assert.Equal(2, mail.Calls);

        options.BoardEmail = " ";
        Assert.False(await Job().RunAsync(CancellationToken.None)); // no recipient
        Assert.Equal(2, mail.Calls);
    }

    private sealed class RecordingEmailService : IEmailService
    {
        private readonly HashSet<string> keys = [];

        public List<TemplatedEmail> Sent { get; } = [];

        public int Calls { get; private set; }

        public Task<bool> EnqueueAsync(TemplatedEmail email, CancellationToken cancellationToken = default)
        {
            Calls++;
            if (email.DeduplicationKey is { } key && !keys.Add(key))
            {
                return Task.FromResult(false);
            }

            Sent.Add(email);
            return Task.FromResult(true);
        }
    }
}
