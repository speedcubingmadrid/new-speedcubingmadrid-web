using Ams.Identity.Infrastructure;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Ams.Identity.Auth;

/// <summary>Server-side sessions (identity.sessions): the cookie only carries the session id.</summary>
internal interface ISessionService
{
    Task<Session> CreateAsync(ApplicationCredential credential, string? ipHash, string? userAgent, string? deviceId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Session>> ListAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>Revokes one of the account's sessions; false when it does not exist or is already revoked.</summary>
    Task<bool> RevokeAsync(Guid accountId, Guid sessionId, CancellationToken cancellationToken = default);

    /// <summary>Revokes every active session except <paramref name="exceptSessionId"/> (null = all). Returns how many.</summary>
    Task<int> RevokeAllExceptAsync(Guid accountId, Guid? exceptSessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Used by the cookie validation: null when the session is revoked or the security stamp changed; otherwise the ward the
    /// session acts on (only while the guardianship is still active).
    /// </summary>
    Task<SessionCheck?> CheckAsync(Guid sessionId, string? securityStamp, CancellationToken cancellationToken = default);

    /// <summary>Makes the session act on <paramref name="wardAccountId"/> (null = the own account). The caller checks the guardianship.</summary>
    Task SetActingAsync(Guid sessionId, Guid? wardAccountId, CancellationToken cancellationToken = default);

    /// <summary>Every session of <paramref name="guardianAccountId"/> acting on <paramref name="wardAccountId"/> goes back to the own account.</summary>
    Task ClearActingAsync(Guid guardianAccountId, Guid wardAccountId, CancellationToken cancellationToken = default);
}

/// <summary>Result of a valid session check: the ward it acts on, if any.</summary>
internal sealed record SessionCheck(Guid? ActingAsAccountId);

internal sealed class SessionService(IdentityDbContext db, IMemoryCache cache, TimeProvider time) : ISessionService
{
    /// <summary>How long a positive validation is cached; revocations evict the entry, so only other instances would lag.</summary>
    private static readonly TimeSpan ValidationCacheTtl = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan LastSeenInterval = TimeSpan.FromMinutes(5);

    /// <summary>Sessions idle for longer than this are not listed (their cookie expired anyway).</summary>
    private static readonly TimeSpan ListWindow = TimeSpan.FromDays(31);

    private sealed record Validated(string? Stamp, Guid? ActingAs);

    private static string CacheKey(Guid sessionId) => "ams:session:" + sessionId.ToString("N");

    public async Task<Session> CreateAsync(ApplicationCredential credential, string? ipHash, string? userAgent, string? deviceId, CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();

        // "Al entrar se abre la última que usó": the last ward this guardian acted on, if the guardianship is still active.
        var lastActing = await db.Accounts.AsNoTracking()
            .Where(a => a.Id == credential.AccountId && a.LastActingAccountId != null)
            .Select(a => a.LastActingAccountId)
            .FirstOrDefaultAsync(cancellationToken);
        if (lastActing is { } ward && !await db.Guardianships.AnyAsync(
                g => g.GuardianAccountId == credential.AccountId && g.WardAccountId == ward && g.Status == GuardianshipStatus.Active, cancellationToken))
        {
            lastActing = null;
        }

        var session = new Session
        {
            Id = Guid.CreateVersion7(),
            AccountId = credential.AccountId,
            CredentialId = credential.Id,
            CreatedAt = now,
            LastSeenAt = now,
            IpHash = ipHash,
            UserAgent = userAgent is { Length: > 400 } ? userAgent[..400] : userAgent,
            DeviceId = deviceId,
            ActingAsAccountId = lastActing,
        };
        db.Sessions.Add(session);
        await db.SaveChangesAsync(cancellationToken);
        return session;
    }

    public async Task<IReadOnlyList<Session>> ListAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var since = time.GetUtcNow() - ListWindow;
        return await db.Sessions.AsNoTracking()
            .Where(s => s.AccountId == accountId && s.RevokedAt == null && s.LastSeenAt > since)
            .OrderByDescending(s => s.LastSeenAt)
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> RevokeAsync(Guid accountId, Guid sessionId, CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        var rows = await db.Sessions
            .Where(s => s.Id == sessionId && s.AccountId == accountId && s.RevokedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, now), cancellationToken);
        cache.Remove(CacheKey(sessionId));
        return rows > 0;
    }

    public async Task<int> RevokeAllExceptAsync(Guid accountId, Guid? exceptSessionId, CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        var query = db.Sessions.Where(s => s.AccountId == accountId && s.RevokedAt == null && s.Id != exceptSessionId);
        var ids = await query.Select(s => s.Id).ToListAsync(cancellationToken);
        var rows = await query.ExecuteUpdateAsync(set => set.SetProperty(s => s.RevokedAt, now), cancellationToken);
        foreach (var id in ids)
        {
            cache.Remove(CacheKey(id));
        }

        return rows;
    }

    public async Task<SessionCheck?> CheckAsync(Guid sessionId, string? securityStamp, CancellationToken cancellationToken = default)
    {
        if (cache.TryGetValue(CacheKey(sessionId), out Validated? cached) && cached!.Stamp == securityStamp)
        {
            return new SessionCheck(cached.ActingAs);
        }

        var row = await db.Sessions.AsNoTracking()
            .Where(s => s.Id == sessionId && s.RevokedAt == null)
            .Join(db.Credentials, s => s.CredentialId, c => c.Id, (s, c) => new
            {
                s.AccountId,
                s.LastSeenAt,
                s.ActingAsAccountId,
                c.SecurityStamp,
                // Re-checked on every validation: a guardianship that ended stops the acting state at once.
                ActingAllowed = s.ActingAsAccountId != null && db.Guardianships.Any(g =>
                    g.GuardianAccountId == s.AccountId && g.WardAccountId == s.ActingAsAccountId && g.Status == GuardianshipStatus.Active),
            })
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null || row.SecurityStamp != securityStamp)
        {
            cache.Remove(CacheKey(sessionId));
            return null;
        }

        var now = time.GetUtcNow();
        if (row.ActingAsAccountId is not null && !row.ActingAllowed)
        {
            await db.Sessions.Where(s => s.Id == sessionId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.ActingAsAccountId, (Guid?)null), cancellationToken);
        }

        if (now - row.LastSeenAt >= LastSeenInterval)
        {
            await db.Sessions.Where(s => s.Id == sessionId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastSeenAt, now), cancellationToken);
        }

        var acting = row.ActingAllowed ? row.ActingAsAccountId : null;
        cache.Set(CacheKey(sessionId), new Validated(row.SecurityStamp, acting), ValidationCacheTtl);
        return new SessionCheck(acting);
    }

    public async Task SetActingAsync(Guid sessionId, Guid? wardAccountId, CancellationToken cancellationToken = default)
    {
        await db.Sessions.Where(s => s.Id == sessionId)
            .ExecuteUpdateAsync(set => set.SetProperty(s => s.ActingAsAccountId, wardAccountId), cancellationToken);
        cache.Remove(CacheKey(sessionId));
    }

    public async Task ClearActingAsync(Guid guardianAccountId, Guid wardAccountId, CancellationToken cancellationToken = default)
    {
        var query = db.Sessions.Where(s => s.AccountId == guardianAccountId && s.ActingAsAccountId == wardAccountId);
        var ids = await query.Select(s => s.Id).ToListAsync(cancellationToken);
        await query.ExecuteUpdateAsync(set => set.SetProperty(s => s.ActingAsAccountId, (Guid?)null), cancellationToken);
        foreach (var id in ids)
        {
            cache.Remove(CacheKey(id));
        }
    }
}

/// <summary>
/// <c>OnValidatePrincipal</c>: rejects cookies of revoked sessions or with an outdated security stamp, and adds the
/// <c>acting_as</c> claim when the session acts on a ward (the cookie itself never carries it: <c>sub</c> is always the
/// own account and the acting state lives on the server).
/// </summary>
internal static class SessionCookieValidator
{
    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        var check = Guid.TryParse(principal?.FindFirst(AuthConstants.ClaimSession)?.Value, out var sessionId)
            ? await context.HttpContext.RequestServices.GetRequiredService<ISessionService>()
                .CheckAsync(sessionId, principal?.FindFirst(AuthConstants.ClaimStamp)?.Value, context.HttpContext.RequestAborted)
            : null;
        if (check is null)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(AuthConstants.Scheme);
            return;
        }

        if (principal!.Identity is System.Security.Claims.ClaimsIdentity identity)
        {
            foreach (var claim in identity.FindAll(AuthConstants.ClaimActingAs).ToList())
            {
                identity.RemoveClaim(claim);
            }

            if (check.ActingAsAccountId is { } ward)
            {
                identity.AddClaim(new System.Security.Claims.Claim(AuthConstants.ClaimActingAs, ward.ToString()));
            }
        }
    }
}
