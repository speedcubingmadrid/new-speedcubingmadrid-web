using System.Diagnostics.CodeAnalysis;
using Ams.SharedKernel.Configuration;

namespace Ams.Api.Hosting;

/// <summary>Refuses to start when the Stripe keys do not match the app mode (live keys in Staging, test keys in Production).</summary>
internal static class ModeGuard
{
    public static void Verify(AppMode mode, params string?[] stripeKeys)
    {
        foreach (var key in stripeKeys.Where(k => !string.IsNullOrWhiteSpace(k)))
        {
            var live = key!.Contains("_live_", StringComparison.Ordinal);
            var test = key.Contains("_test_", StringComparison.Ordinal);
            if (mode == AppMode.Staging && live)
            {
                throw Refuse("a live Stripe key is configured while App:Mode is Staging");
            }

            if (mode == AppMode.Production && test)
            {
                throw Refuse("a test Stripe key is configured while App:Mode is Production");
            }
        }
    }

    /// <summary>
    /// Outside Development the Data Protection key ring must be persisted to a volume: otherwise keys live only inside
    /// the container and every redeploy makes encrypted columns (NIF, birth date, guardian data) unreadable.
    /// </summary>
    public static void VerifyDataProtection(bool isDevelopment, string? keysPath)
    {
        if (!isDevelopment && string.IsNullOrWhiteSpace(keysPath))
        {
            throw Refuse("DataProtection:KeysPath is not set outside Development (encrypted data would be lost on restart)");
        }
    }

    [SuppressMessage("Design", "CA1303", Justification = "Operator-facing startup message.")]
    private static InvalidOperationException Refuse(string reason) =>
        new($"ModeGuard: refusing to start, {reason}.");
}
