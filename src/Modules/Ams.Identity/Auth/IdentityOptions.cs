namespace Ams.Identity.Auth;

/// <summary>Section <c>Identity:RateLimits</c>: permits per window per partition.</summary>
internal sealed class IdentityRateLimitOptions
{
    public const string SectionName = "Identity:RateLimits";

    /// <summary>Anonymous auth endpoints per client IP, per minute.</summary>
    public int AuthIpPerMinute { get; set; } = 20;

    /// <summary>Sensitive authenticated endpoints (password, e-mail) per account, per minute.</summary>
    public int AuthAccountPerMinute { get; set; } = 10;

    /// <summary><c>forgot-password</c> per client IP, per hour.</summary>
    public int ForgotPerHour { get; set; } = 5;
}

internal static class AuthConstants
{
    public const string Scheme = "ams";
    public const string CookieName = "__Host-ams";
    public const string DeviceCookieName = "__Host-ams-device";
    public const string CsrfCookieName = "__Host-ams-csrf";
    public const string CsrfHeaderName = "X-CSRF-TOKEN";

    public const string ClaimSub = "sub";
    public const string ClaimCredential = "cid";
    public const string ClaimSession = "sid";
    public const string ClaimStamp = "sst";

    /// <summary>Added per request by the session validator while a guardian acts on a ward (never stored in the cookie).</summary>
    public const string ClaimActingAs = "acting_as";

    public const string PolicyAuthIp = "auth-ip";
    public const string PolicyAuthAccount = "auth-account";
    public const string PolicyForgot = "forgot";

    public static readonly TimeSpan SessionIdle = TimeSpan.FromHours(12);
    public static readonly TimeSpan RememberMe = TimeSpan.FromDays(30);
}
