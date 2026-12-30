using System.Collections.Concurrent;

namespace Ams.Google.Testing;

/// <summary>In-memory <see cref="IGoogleGroupMembers"/> for tests and local development.</summary>
public sealed class FakeGoogleGroupMembers : IGoogleGroupMembers
{
    private readonly ConcurrentDictionary<(string Group, string Member), bool> _members = new();

    /// <summary>When true every call throws <see cref="GoogleApiException"/>.</summary>
    public bool Fail { get; set; }

    /// <summary>Addresses that Google refuses to add (for example an outside address the group does not accept).</summary>
    public HashSet<string> Refused { get; } = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyCollection<string> Of(string group) =>
        [.. _members.Keys.Where(k => k.Group == Normalize(group)).Select(k => k.Member).Order(StringComparer.Ordinal)];

    public FakeGoogleGroupMembers Put(string group, string member)
    {
        _members[(Normalize(group), Normalize(member))] = true;
        return this;
    }

    public Task<IReadOnlyCollection<string>> ListAsync(string groupEmail, CancellationToken cancellationToken = default)
    {
        Check();
        return Task.FromResult(Of(groupEmail));
    }

    public Task<bool> AddAsync(string groupEmail, string memberEmail, CancellationToken cancellationToken = default)
    {
        Check();
        if (Refused.Contains(memberEmail))
        {
            throw new GoogleApiException("Fake Google: address refused.");
        }

        return Task.FromResult(_members.TryAdd((Normalize(groupEmail), Normalize(memberEmail)), true));
    }

    public Task<bool> RemoveAsync(string groupEmail, string memberEmail, CancellationToken cancellationToken = default)
    {
        Check();
        return Task.FromResult(_members.TryRemove((Normalize(groupEmail), Normalize(memberEmail)), out _));
    }

    private void Check()
    {
        if (Fail)
        {
            throw new GoogleApiException("Fake Google: failure requested.");
        }
    }

    private static string Normalize(string value) => value.Trim().ToLowerInvariant();
}
