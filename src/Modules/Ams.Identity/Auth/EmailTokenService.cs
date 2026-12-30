using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Ams.Identity.Auth;

/// <summary>One-time e-mail tokens (D-008): random 32 bytes, SHA-256 hash stored, valid 1 h (24 h for "close all sessions"), single use.</summary>
internal sealed class EmailTokenService(IdentityDbContext db, TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(1);

    /// <summary>The alert e-mails stay in an inbox longer than a reset link: the "it was not me" link lasts a day.</summary>
    public static readonly TimeSpan CloseSessionsLifetime = TimeSpan.FromHours(24);

    /// <summary>The reactivation link of a deactivated account: 7 days (a new one can be asked from the login page).</summary>
    public static readonly TimeSpan ReactivationLifetime = TimeSpan.FromDays(7);

    /// <summary>Creates a token (the plain value is only returned here, to be mailed) and voids older unused ones of the same purpose.</summary>
    public async Task<string> IssueAsync(Guid accountId, EmailTokenPurpose purpose, string? newEmail = null, CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        await db.EmailTokens
            .Where(t => t.AccountId == accountId && t.Purpose == purpose && t.UsedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.UsedAt, now), cancellationToken);
        return await AddAsync(accountId, purpose, newEmail, Lifetime, cancellationToken);
    }

    /// <summary>
    /// A "close all sessions" token for an alert e-mail. Older ones stay valid (each alert mail carries its own link and the
    /// owner may open any of them); every one is single use and expires after 24 h.
    /// </summary>
    /// <summary>A reactivation token (voids older unused ones), valid <see cref="ReactivationLifetime"/>.</summary>
    public async Task<string> IssueReactivationAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        await db.EmailTokens
            .Where(t => t.AccountId == accountId && t.Purpose == EmailTokenPurpose.ReactivateAccount && t.UsedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.UsedAt, now), cancellationToken);
        return await AddAsync(accountId, EmailTokenPurpose.ReactivateAccount, null, ReactivationLifetime, cancellationToken);
    }

    public Task<string> IssueCloseSessionsAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        AddAsync(accountId, EmailTokenPurpose.CloseSessions, null, CloseSessionsLifetime, cancellationToken);

    /// <summary>Guardian and own-access invitations: 7 days (they wait in someone else's inbox).</summary>
    public static readonly TimeSpan InvitationLifetime = TimeSpan.FromDays(7);

    /// <summary>
    /// An invitation about the ward <paramref name="wardAccountId"/> sent to <paramref name="email"/>. Voids older unused ones of
    /// the same purpose for that ward and e-mail (a second invitation replaces the first).
    /// </summary>
    public async Task<string> IssueInvitationAsync(Guid wardAccountId, EmailTokenPurpose purpose, string email, CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        await db.EmailTokens
            .Where(t => t.AccountId == wardAccountId && t.Purpose == purpose && t.NewEmail == email && t.UsedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.UsedAt, now), cancellationToken);
        return await AddAsync(wardAccountId, purpose, email, InvitationLifetime, cancellationToken);
    }

    /// <summary>The token if it is valid right now, without using it (the caller checks more rules, then calls <see cref="ConsumeAsync"/>).</summary>
    public async Task<EmailToken?> PeekAsync(string? token, EmailTokenPurpose purpose, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200)
        {
            return null;
        }

        var hash = TokenHasher.Hash(token);
        var now = time.GetUtcNow();
        return await db.EmailTokens.AsNoTracking()
            .FirstOrDefaultAsync(t => t.TokenHash == hash && t.Purpose == purpose && t.UsedAt == null && t.ExpiresAt > now, cancellationToken);
    }

    private async Task<string> AddAsync(Guid accountId, EmailTokenPurpose purpose, string? newEmail, TimeSpan lifetime, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var token = TokenHasher.Generate();
        db.EmailTokens.Add(new EmailToken
        {
            Id = Guid.CreateVersion7(),
            AccountId = accountId,
            Purpose = purpose,
            TokenHash = TokenHasher.Hash(token),
            NewEmail = newEmail,
            CreatedAt = now,
            ExpiresAt = now + lifetime,
        });
        await db.SaveChangesAsync(cancellationToken);
        return token;
    }

    /// <summary>Atomically marks the token used and returns it; null when unknown, expired, used or of another purpose.</summary>
    public async Task<EmailToken?> ConsumeAsync(string? token, EmailTokenPurpose purpose, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200)
        {
            return null;
        }

        var hash = TokenHasher.Hash(token);
        var now = time.GetUtcNow();
        var rows = await db.EmailTokens
            .Where(t => t.TokenHash == hash && t.Purpose == purpose && t.UsedAt == null && t.ExpiresAt > now)
            .ExecuteUpdateAsync(set => set.SetProperty(t => t.UsedAt, now), cancellationToken);
        return rows == 0 ? null : await db.EmailTokens.AsNoTracking().FirstAsync(t => t.TokenHash == hash, cancellationToken);
    }
}
