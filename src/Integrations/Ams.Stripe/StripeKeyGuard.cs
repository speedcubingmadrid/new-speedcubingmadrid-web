using Ams.SharedKernel.Configuration;

namespace Ams.Stripe;

/// <summary>
/// Refuses live keys anywhere but <c>App:Mode=Production</c>. Complements <c>ModeGuard</c> in the host (which also refuses
/// test keys in Production and checks the publishable key): this one is part of the integration so it cannot be forgotten.
/// </summary>
public static class StripeKeyGuard
{
    public static bool IsLiveKey(string? key) =>
        !string.IsNullOrWhiteSpace(key) && key.Contains("_live_", StringComparison.Ordinal);

    /// <summary>Returns an error message or <c>null</c> when the key may be used in <paramref name="mode"/>.</summary>
    public static string? Check(string? secretKey, AppMode mode) =>
        IsLiveKey(secretKey) && mode != AppMode.Production
            ? "Stripe:SecretKey is a live key but App:Mode is not Production; use a test key (sk_test_...)."
            : null;
}
