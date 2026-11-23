namespace Ams.SharedKernel.Logging;

public sealed class ErrorBurstOptions
{
    /// <summary>Number of 5xx responses inside <see cref="Window"/> that triggers an alert.</summary>
    public int Threshold { get; set; } = 5;

    public TimeSpan Window { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Minimum time between two alerts.</summary>
    public TimeSpan Throttle { get; set; } = TimeSpan.FromMinutes(30);
}

/// <summary>
/// Sliding-window counter for server errors. <see cref="Record"/> returns true at most once per
/// <see cref="ErrorBurstOptions.Throttle"/> period, when the threshold is reached. Thread-safe.
/// </summary>
public sealed class ErrorBurstDetector(ErrorBurstOptions options, TimeProvider time)
{
    private readonly Queue<DateTimeOffset> _hits = new();
    private readonly Lock _gate = new();
    private DateTimeOffset? _lastAlert;

    public bool Record()
    {
        var now = time.GetUtcNow();
        lock (_gate)
        {
            _hits.Enqueue(now);
            while (_hits.Count > 0 && now - _hits.Peek() > options.Window)
            {
                _hits.Dequeue();
            }

            if (_hits.Count < options.Threshold)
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
}
