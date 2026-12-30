using System.Globalization;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ams.Identity.Auth;

/// <summary>Absolute links placed in e-mails, built from <c>App:PublicBaseUrl</c>.</summary>
internal sealed class AuthLinks(IOptions<AppOptions> app)
{
    private string Base => app.Value.PublicBaseUrl.TrimEnd('/');

    public string Login => Base + "/acceder";

    public string Reset => Base + "/recuperar";

    public string ConfirmEmail(string token) => Base + "/confirmar-correo?token=" + Uri.EscapeDataString(token);

    public string ResetPassword(string token) => Base + "/recuperar?token=" + Uri.EscapeDataString(token);

    /// <summary>Web page that asks for confirmation (GET changes nothing) and then POSTs the token to <c>/api/auth/close-sessions</c>.</summary>
    public string Reactivate(string token) => Base + "/reactivar-cuenta?token=" + Uri.EscapeDataString(token);

    /// <summary>The people search of the admin panel (board mails about WCA conflicts).</summary>
    public string AdminPeople => Base + "/admin/personas";

    public string Account => Base + "/cuenta";

    public string CloseSessions(string token) => Base + "/cerrar-sesiones?token=" + Uri.EscapeDataString(token);

    /// <summary>Page where an invited person accepts being a guardian of a child (signed in with their own account).</summary>
    public string GuardianInvitation(string token) => Base + "/tutela?token=" + Uri.EscapeDataString(token);

    /// <summary>Page where a child creates its own password (own access).</summary>
    public string WardAccess(string token) => Base + "/acceso-propio?token=" + Uri.EscapeDataString(token);
}

/// <summary>
/// Creates the session row and the <c>ams</c> cookie, and detects new devices. A device is identified by a long-lived,
/// random, non-authenticating cookie (<c>__Host-ams-device</c>); only its SHA-256 is stored in <c>known_devices</c>.
/// A login from an unknown device mails an alert, except for the very first device of the account.
/// </summary>
internal sealed class SignInService(
    ISessionService sessions,
    IdentityDbContext db,
    IHttpContextAccessor accessor,
    IdentityMailer mailer,
    AuthLinks links,
    EmailTokenService tokens,
    TimeProvider time)
{
    public static string? HashIp(IPAddress? ip) =>
        ip is null ? null : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(ip.ToString())));

    public static ClaimsPrincipal BuildPrincipal(ApplicationCredential credential, Guid sessionId)
    {
        var identity = new ClaimsIdentity(
            [
                new Claim(AuthConstants.ClaimSub, credential.AccountId.ToString()),
                new Claim(AuthConstants.ClaimCredential, credential.Id.ToString()),
                new Claim(AuthConstants.ClaimSession, sessionId.ToString()),
                new Claim(AuthConstants.ClaimStamp, credential.SecurityStamp ?? string.Empty),
            ],
            AuthConstants.Scheme,
            nameType: AuthConstants.ClaimSub,
            roleType: ClaimTypes.Role);
        return new ClaimsPrincipal(identity);
    }

    public async Task<Guid> SignInAsync(ApplicationCredential credential, bool rememberMe, CancellationToken cancellationToken = default)
    {
        var http = accessor.HttpContext ?? throw new InvalidOperationException("Signing in requires an HTTP request.");
        var deviceId = ReadOrCreateDeviceId(http);
        var session = await sessions.CreateAsync(
            credential,
            HashIp(http.Connection.RemoteIpAddress),
            http.Request.Headers.UserAgent.ToString() is { Length: > 0 } ua ? ua : null,
            deviceId,
            cancellationToken);

        await TrackDeviceAsync(credential, deviceId, session.UserAgent, cancellationToken);

        var now = time.GetUtcNow();
        await http.SignInAsync(
            AuthConstants.Scheme,
            BuildPrincipal(credential, session.Id),
            new AuthenticationProperties
            {
                IsPersistent = rememberMe,
                IssuedUtc = now,
                ExpiresUtc = now + (rememberMe ? AuthConstants.RememberMe : AuthConstants.SessionIdle),
                AllowRefresh = true,
            });
        return session.Id;
    }

    /// <summary>Re-issues the cookie of the current session with the credential's new security stamp, keeping its lifetime.</summary>
    public async Task ReissueAsync(ApplicationCredential credential, Guid sessionId)
    {
        var http = accessor.HttpContext ?? throw new InvalidOperationException("Requires an HTTP request.");
        var current = await http.AuthenticateAsync(AuthConstants.Scheme);
        if (current.Succeeded)
        {
            await http.SignInAsync(AuthConstants.Scheme, BuildPrincipal(credential, sessionId), current.Properties);
        }
    }

    private static string ReadOrCreateDeviceId(HttpContext http)
    {
        var raw = http.Request.Cookies[AuthConstants.DeviceCookieName];
        if (string.IsNullOrEmpty(raw) || raw.Length is < 20 or > 100)
        {
            raw = TokenHasher.Generate();
            http.Response.Cookies.Append(AuthConstants.DeviceCookieName, raw, new CookieOptions
            {
                HttpOnly = true,
                Secure = true,
                SameSite = SameSiteMode.Lax,
                Path = "/",
                MaxAge = TimeSpan.FromDays(365),
                IsEssential = true,
            });
        }

        return TokenHasher.Hash(raw);
    }

    private async Task TrackDeviceAsync(ApplicationCredential credential, string deviceId, string? userAgent, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var known = await db.KnownDevices.FirstOrDefaultAsync(d => d.AccountId == credential.AccountId && d.DeviceId == deviceId, cancellationToken);
        if (known is not null)
        {
            known.LastSeenAt = now;
            await db.SaveChangesAsync(cancellationToken);
            return;
        }

        var firstDevice = !await db.KnownDevices.AnyAsync(d => d.AccountId == credential.AccountId, cancellationToken);
        db.KnownDevices.Add(new KnownDevice
        {
            Id = Guid.CreateVersion7(),
            AccountId = credential.AccountId,
            DeviceId = deviceId,
            UserAgent = userAgent,
            FirstSeenAt = now,
            LastSeenAt = now,
        });
        await db.SaveChangesAsync(cancellationToken);

        if (!firstDevice && credential.UserName is { } to)
        {
            var name = await db.Accounts.Where(a => a.Id == credential.AccountId).Select(a => a.FirstName).FirstOrDefaultAsync(cancellationToken);
            var when = TimeZoneInfo.ConvertTime(now, MadridClock.Zone).ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);
            var closeToken = await tokens.IssueCloseSessionsAsync(credential.AccountId, cancellationToken);
            mailer.Enqueue(IdentityEmails.NewDevice(to, name, DescribeUserAgent(userAgent), when, links.Reset, links.CloseSessions(closeToken), credential.AccountId));
        }
    }

    private static string DescribeUserAgent(string? userAgent) =>
        string.IsNullOrWhiteSpace(userAgent) ? "navegador desconocido" : (userAgent.Length > 120 ? userAgent[..120] : userAgent);
}
