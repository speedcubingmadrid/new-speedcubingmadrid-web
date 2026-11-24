using System.Net.Http.Headers;

namespace Ams.Wca;

internal static class WcaRetryDelay
{
    /// <summary>Delay before retry number <paramref name="attempt"/> (0-based): Retry-After when present (capped), else the configured delay.</summary>
    public static TimeSpan Compute(WcaOptions options, int attempt, RetryConditionHeaderValue? retryAfter, DateTimeOffset now)
    {
        var configured = options.EffectiveRetryDelays.Length == 0
            ? TimeSpan.Zero
            : options.EffectiveRetryDelays[Math.Min(attempt, options.EffectiveRetryDelays.Length - 1)];

        TimeSpan? server = retryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - now,
            _ => null,
        };

        if (server is null)
        {
            return configured;
        }

        var wait = server.Value < TimeSpan.Zero ? TimeSpan.Zero : server.Value;
        return wait > options.MaxRetryAfter ? options.MaxRetryAfter : wait;
    }
}
