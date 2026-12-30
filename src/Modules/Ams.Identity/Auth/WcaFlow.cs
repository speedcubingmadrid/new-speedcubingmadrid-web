using System.Text.Json;
using Ams.Identity.Domain;
using Ams.Wca;
using Microsoft.AspNetCore.DataProtection;

namespace Ams.Identity.Auth;

/// <summary>What the browser was doing when it left for the WCA: signing in (or up) or linking the signed-in account.</summary>
internal enum WcaFlowMode
{
    Login,
    Link,

    /// <summary>A guardian links the WCA account of a child it acts on (the child has no own access).</summary>
    LinkWard,
}

/// <summary>
/// The round trip to the WCA, kept in the protected <c>__Host-ams-wca</c> cookie (10 minutes, one use): the <c>state</c> value
/// the callback must echo, the PKCE verifier, where to go back and, for a link, which account and security stamp started it.
/// </summary>
internal sealed record WcaFlowState(
    WcaFlowMode Mode,
    string State,
    string Verifier,
    string ReturnUrl,
    Guid? AccountId,
    string? Stamp,
    DateTimeOffset ExpiresAt);

/// <summary>
/// The WCA person of a sign-in that matched no account, kept in the protected <c>__Host-ams-wca-signup</c> cookie (30 minutes)
/// until the person gives the e-mail on <c>/registro?wca=1</c>.
/// </summary>
internal sealed record WcaSignup(int UserId, string? WcaId, string Name, string? CountryIso2, string ReturnUrl, DateTimeOffset ExpiresAt);

/// <summary>
/// A WCA account the signed-in person brought back from the WCA to link, kept in the protected <c>__Host-ams-wca-link</c> cookie
/// (10 minutes) until they confirm on "Mi cuenta" that it is theirs. The WCA cannot be made to ask for its password again (no
/// working <c>prompt=login</c>), so a browser already signed in to someone else's WCA account would otherwise link that one.
/// </summary>
internal sealed record WcaPendingLink(
    Guid AccountId,
    string Stamp,
    int UserId,
    string? WcaId,
    string Name,
    string? CountryIso2,
    DateTimeOffset ExpiresAt)
{
    public WcaPerson Person => new(UserId, WcaId, Name, CountryIso2);
}

/// <summary>Reads and writes the WCA cookies. Both are HttpOnly, Secure, SameSite=Lax (the callback is a top-level GET from the WCA).</summary>
internal sealed class WcaCookies(IDataProtectionProvider dataProtection, TimeProvider time)
{
    public const string FlowCookie = "__Host-ams-wca";
    public const string SignupCookie = "__Host-ams-wca-signup";
    public const string LinkCookie = "__Host-ams-wca-link";

    public static readonly TimeSpan FlowLifetime = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan SignupLifetime = TimeSpan.FromMinutes(30);

    private readonly IDataProtector _flow = dataProtection.CreateProtector("Ams.Identity.wca.flow");
    private readonly IDataProtector _signup = dataProtection.CreateProtector("Ams.Identity.wca.signup");
    private readonly IDataProtector _link = dataProtection.CreateProtector("Ams.Identity.wca.link");

    public WcaFlowState StartFlow(HttpContext http, WcaFlowMode mode, string verifier, string returnUrl, Guid? accountId, string? stamp)
    {
        var state = new WcaFlowState(mode, TokenHasher.Generate(), verifier, returnUrl, accountId, stamp, time.GetUtcNow() + FlowLifetime);
        Write(http, FlowCookie, _flow.Protect(JsonSerializer.Serialize(state)), FlowLifetime);
        return state;
    }

    /// <summary>The flow of this browser (removed: a state is used once), or null when missing, tampered with or expired.</summary>
    public WcaFlowState? TakeFlow(HttpContext http)
    {
        var flow = Read<WcaFlowState>(http, FlowCookie, _flow);
        Delete(http, FlowCookie);
        return flow is not null && flow.ExpiresAt > time.GetUtcNow() ? flow : null;
    }

    public void SaveSignup(HttpContext http, WcaSignup signup) =>
        Write(http, SignupCookie, _signup.Protect(JsonSerializer.Serialize(signup with { ExpiresAt = time.GetUtcNow() + SignupLifetime })), SignupLifetime);

    public WcaSignup? ReadSignup(HttpContext http)
    {
        var signup = Read<WcaSignup>(http, SignupCookie, _signup);
        return signup is not null && signup.ExpiresAt > time.GetUtcNow() ? signup : null;
    }

    public static void DeleteSignup(HttpContext http) => Delete(http, SignupCookie);

    public void SavePendingLink(HttpContext http, WcaPendingLink link) =>
        Write(http, LinkCookie, _link.Protect(JsonSerializer.Serialize(link with { ExpiresAt = time.GetUtcNow() + FlowLifetime })), FlowLifetime);

    /// <summary>The WCA account waiting for confirmation, only for <paramref name="accountId"/> (the account that started the link).</summary>
    public WcaPendingLink? ReadPendingLink(HttpContext http, Guid accountId)
    {
        var link = Read<WcaPendingLink>(http, LinkCookie, _link);
        return link is not null && link.AccountId == accountId && link.ExpiresAt > time.GetUtcNow() ? link : null;
    }

    public static void DeletePendingLink(HttpContext http) => Delete(http, LinkCookie);

    private static T? Read<T>(HttpContext http, string name, IDataProtector protector)
        where T : class
    {
        var raw = http.Request.Cookies[name];
        if (string.IsNullOrEmpty(raw) || raw.Length > 4000)
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<T>(protector.Unprotect(raw));
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or JsonException or FormatException)
        {
            return null;
        }
    }

    private static void Write(HttpContext http, string name, string value, TimeSpan lifetime) =>
        http.Response.Cookies.Append(name, value, Options(lifetime));

    private static void Delete(HttpContext http, string name) =>
        http.Response.Cookies.Delete(name, Options(null));

    private static CookieOptions Options(TimeSpan? lifetime) => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Lax,
        Path = "/",
        MaxAge = lifetime,
        IsEssential = true,
    };
}
