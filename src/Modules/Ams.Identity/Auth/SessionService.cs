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

    /// <summary>Used by the cookie validation: true when the session is active and the security stamp still matches.</summary>
    Task<bool> IsActiveAsync(Guid sessionId, string? securityStamp, CancellationToken cancellationToken = default);
}

internal sealed class SessionService(IdentityDbContext db, IMemoryCache cache, TimeProvider time) : ISessionService
{
    /// <summary>How long a positive validation is cached; revocations evict the entry, so only other instances would lag.</summary>
    private static readonly TimeSpan ValidationCacheTtl = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan LastSeenInterval = TimeSpan.FromMinutes(5);

    /// <summary>Sessions idle for longer than this are not listed (their cookie expired anyway).</summary>
    private static readonly TimeSpan ListWindow = TimeSpan.FromDays(31);

    private sealed record Validated(string? Stamp);

    private static string CacheKey(Guid sessionId) => "ams:session:" + sessionId.ToString("N");

    public async Task<Session> CreateAsync(ApplicationCredential credential, string? ipHash, string? userAgent, string? deviceId, CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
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

    public async Task<bool> IsActiveAsync(Guid sessionId, string? securityStamp, CancellationToken cancellationToken = default)
    {
        if (cache.TryGetValue(CacheKey(sessionId), out Validated? cached) && cached!.Stamp == securityStamp)
        {
            return true;
        }

        var row = await db.Sessions.AsNoTracking()
            .Where(s => s.Id == sessionId && s.RevokedAt == null)
            .Join(db.Credentials, s => s.CredentialId, c => c.Id, (s, c) => new { s.LastSeenAt, c.SecurityStamp })
            .FirstOrDefaultAsync(cancellationToken);
        if (row is null || row.SecurityStamp != securityStamp)
        {
            cache.Remove(CacheKey(sessionId));
            return false;
        }

        var now = time.GetUtcNow();
        if (now - row.LastSeenAt >= LastSeenInterval)
        {
            await db.Sessions.Where(s => s.Id == sessionId)
                .ExecuteUpdateAsync(set => set.SetProperty(s => s.LastSeenAt, now), cancellationToken);
        }

        cache.Set(CacheKey(sessionId), new Validated(row.SecurityStamp), ValidationCacheTtl);
        return true;
    }
}

/// <summary><c>OnValidatePrincipal</c>: rejects cookies of revoked sessions or with an outdated security stamp.</summary>
internal static class SessionCookieValidator
{
    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var principal = context.Principal;
        var ok = Guid.TryParse(principal?.FindFirst(AuthConstants.ClaimSession)?.Value, out var sessionId)
            && await context.HttpContext.RequestServices.GetRequiredService<ISessionService>()
                .IsActiveAsync(sessionId, principal?.FindFirst(AuthConstants.ClaimStamp)?.Value, context.HttpContext.RequestAborted);
        if (!ok)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(AuthConstants.Scheme);
        }
    }
}
