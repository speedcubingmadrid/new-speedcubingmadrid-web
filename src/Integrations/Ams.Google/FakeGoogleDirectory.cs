using System.Collections.Concurrent;

namespace Ams.Google.Testing;

/// <summary>In-memory <see cref="IGoogleDirectory"/> for tests: membership is whatever <see cref="Add"/> / <see cref="Remove"/> set.</summary>
public sealed class FakeGoogleDirectory : IGoogleDirectory
{
    private readonly ConcurrentDictionary<(string Group, string Member), bool> _members = new();

    /// <summary>When true every call throws <see cref="GoogleApiException"/> (Google unreachable).</summary>
    public bool Fail { get; set; }

    public int Calls => _calls;

    private int _calls;

    public FakeGoogleDirectory Add(string group, string member)
    {
        _members[(Normalize(group), Normalize(member))] = true;
        return this;
    }

    public FakeGoogleDirectory Remove(string group, string member)
    {
        _members.TryRemove((Normalize(group), Normalize(member)), out _);
        return this;
    }

    public Task<bool> IsMemberAsync(string groupEmail, string memberEmail, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        if (Fail)
        {
            throw new GoogleApiException("Fake Google directory: failure requested.");
        }

        return Task.FromResult(_members.ContainsKey((Normalize(groupEmail), Normalize(memberEmail))));
    }

    private static string Normalize(string value) => value.Trim().ToLowerInvariant();
}
