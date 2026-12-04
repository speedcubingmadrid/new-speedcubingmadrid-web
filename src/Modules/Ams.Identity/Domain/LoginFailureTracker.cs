using System.Collections.Concurrent;

namespace Ams.Identity.Domain;

/// <summary>
/// Counts failed logins per <c>IP + e-mail</c> key (the key is built the same way for unknown and existing e-mails, so the
/// counter reveals nothing). From <see cref="AltchaThreshold"/> failures on, the login requires ALTCHA. In memory, single instance.
/// </summary>
internal sealed class LoginFailureTracker(TimeProvider time)
{
    public const int AltchaThreshold = 3;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Expires)> _failures = new();

    public static string Key(string? ip, string email) => (ip ?? "unknown") + "|" + email;

    public int Count(string key) =>
        _failures.TryGetValue(key, out var entry) && entry.Expires > time.GetUtcNow() ? entry.Count : 0;

    public bool RequiresAltcha(string key) => Count(key) >= AltchaThreshold;

    /// <summary>Registers a failure and returns the new count. The window restarts at each failure.</summary>
    public int RecordFailure(string key)
    {
        var now = time.GetUtcNow();
        if (_failures.Count > 10_000)
        {
            foreach (var (k, v) in _failures)
            {
                if (v.Expires <= now)
                {
                    _failures.TryRemove(k, out _);
                }
            }
        }

        return _failures.AddOrUpdate(
            key,
            _ => (1, now + Window),
            (_, old) => (old.Expires > now ? old.Count + 1 : 1, now + Window)).Count;
    }

    public void Reset(string key) => _failures.TryRemove(key, out _);
}
