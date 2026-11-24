using Ams.Api.Hosting;

namespace Ams.Api.IntegrationTests;

public class MemoryWatchdogTests
{
    private const string Sample = "MemTotal:        2000000 kB\nMemFree:          100000 kB\nMemAvailable:     400000 kB\nBuffers: 1 kB\n";

    [Fact]
    public void Used_percent_is_computed_from_available_memory() =>
        Assert.Equal(80.0, ProcMeminfo.UsedPercent(Sample)!.Value, precision: 6);

    [Fact]
    public void Unparsable_content_gives_null() => Assert.Null(ProcMeminfo.UsedPercent("nothing useful"));

    private static readonly DateTimeOffset T0 = new(2026, 11, 15, 10, 0, 0, TimeSpan.Zero);

    private static MemoryPressureTracker Tracker() =>
        new(new MemoryWatchdogOptions { ThresholdPercent = 80, Duration = TimeSpan.FromMinutes(10), Throttle = TimeSpan.FromHours(1) });

    [Fact]
    public void Alerts_only_after_staying_above_the_threshold_long_enough()
    {
        var tracker = Tracker();
        Assert.False(tracker.Observe(90, T0));
        Assert.False(tracker.Observe(90, T0.AddMinutes(9)));
        Assert.True(tracker.Observe(90, T0.AddMinutes(10)));
    }

    [Fact]
    public void Dropping_below_the_threshold_resets_the_timer()
    {
        var tracker = Tracker();
        tracker.Observe(90, T0);
        tracker.Observe(50, T0.AddMinutes(5));
        Assert.False(tracker.Observe(90, T0.AddMinutes(11)));
    }

    [Fact]
    public void Alerts_are_throttled()
    {
        var tracker = Tracker();
        tracker.Observe(90, T0);
        Assert.True(tracker.Observe(90, T0.AddMinutes(10)));
        Assert.False(tracker.Observe(90, T0.AddMinutes(30)));
        Assert.True(tracker.Observe(90, T0.AddMinutes(71)));
    }
}
