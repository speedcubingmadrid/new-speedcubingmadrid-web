using Ams.SharedKernel.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Ams.SharedKernel.Tests;

public class ErrorBurstDetectorTests
{
    private static (ErrorBurstDetector Detector, FakeTimeProvider Time) Create()
    {
        var time = new FakeTimeProvider();
        var options = new ErrorBurstOptions { Threshold = 3, Window = TimeSpan.FromSeconds(60), Throttle = TimeSpan.FromMinutes(30) };
        return (new ErrorBurstDetector(options, time), time);
    }

    [Fact]
    public void Alerts_when_threshold_is_reached_inside_the_window()
    {
        var (detector, _) = Create();
        Assert.False(detector.Record());
        Assert.False(detector.Record());
        Assert.True(detector.Record());
    }

    [Fact]
    public void Errors_outside_the_window_do_not_count()
    {
        var (detector, time) = Create();
        detector.Record();
        detector.Record();
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.False(detector.Record());
    }

    [Fact]
    public void Alerts_are_throttled_then_allowed_again()
    {
        var (detector, time) = Create();
        detector.Record();
        detector.Record();
        Assert.True(detector.Record());

        Assert.False(detector.Record());
        time.Advance(TimeSpan.FromMinutes(10));
        Assert.False(detector.Record());

        time.Advance(TimeSpan.FromMinutes(21));
        detector.Record();
        detector.Record();
        Assert.True(detector.Record());
    }
}
