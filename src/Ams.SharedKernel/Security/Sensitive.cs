using System.Collections.Concurrent;
using System.Reflection;

namespace Ams.SharedKernel.Security;

/// <summary>
/// Marks a property whose value must never reach logs. The Serilog destructuring policy replaces it with
/// <c>***</c>. Combine with an encrypted converter when the value is also stored.
/// </summary>
[AttributeUsage(AttributeTargets.Property | AttributeTargets.Field)]
public sealed class SensitiveAttribute : Attribute;

public static class SensitiveProperties
{
    private static readonly ConcurrentDictionary<Type, string[]> Cache = new();

    /// <summary>Names of the public instance properties of <paramref name="type"/> annotated with <see cref="SensitiveAttribute"/>.</summary>
    public static IReadOnlyCollection<string> Of(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Cache.GetOrAdd(type, static t => t
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.IsDefined(typeof(SensitiveAttribute), inherit: true))
            .Select(p => p.Name)
            .ToArray());
    }
}
