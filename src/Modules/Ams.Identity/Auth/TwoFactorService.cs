using System.Security.Cryptography;
using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Ams.Identity.Auth;

internal sealed record TwoFactorSetup(string Secret, string OtpAuthUri);

/// <summary>Recovery code primitives: 12 characters (60 bits) from an alphabet without look-alikes, shown as <c>XXXX-XXXX-XXXX</c>; only the SHA-256 is stored.</summary>
internal static class RecoveryCodes
{
    public const int Count = 10;
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    private const int Length = 12;

    public static string Generate()
    {
        var chars = new char[Length];
        for (var i = 0; i < Length; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }

        return $"{new string(chars, 0, 4)}-{new string(chars, 4, 4)}-{new string(chars, 8, 4)}";
    }

    /// <summary>Upper-case without spaces or dashes; null when it cannot be a recovery code.</summary>
    public static string? Normalise(string? code)
    {
        if (code is null || code.Length > 30)
        {
            return null;
        }

        var text = new string([.. code.Where(c => c is not (' ' or '-')).Select(char.ToUpperInvariant)]);
        return text.Length == Length && text.All(c => Alphabet.Contains(c, StringComparison.Ordinal)) ? text : null;
    }

    public static string Hash(string normalised) => TokenHasher.Hash("recovery:" + normalised);
}

/// <summary>
/// Optional TOTP second factor for members. The secret is stored encrypted (data protection key ring outside the database);
/// recovery codes are hashed and shown once. A wrong code counts as a failed access (account lockout 5 / 15 min, same as the password).
/// </summary>
internal sealed class TwoFactorService(IdentityDbContext db, CredentialService credentials, TimeProvider time)
{
    public const string Issuer = "AMS";

    /// <summary>Creates (or replaces, while not yet enabled) the pending secret. Null when 2FA is already enabled.</summary>
    public async Task<TwoFactorSetup?> SetupAsync(ApplicationCredential credential)
    {
        if (credential.TwoFactorEnabled)
        {
            return null;
        }

        var secret = Totp.GenerateSecret();
        credential.TotpSecret = secret;
        credential.TotpLastStep = null;
        var result = await credentials.UpdateAsync(credential);
        return result.Succeeded ? new TwoFactorSetup(secret, Totp.OtpAuthUri(Issuer, credential.UserName ?? string.Empty, secret)) : null;
    }

    /// <summary>Checks the first code against the pending secret, enables 2FA and returns the recovery codes (null when the code is wrong or there is no pending setup).</summary>
    public async Task<string[]?> ConfirmAsync(ApplicationCredential credential, string? code, CancellationToken cancellationToken = default)
    {
        if (credential.TwoFactorEnabled || credential.TotpSecret is null)
        {
            return null;
        }

        if (Totp.Verify(credential.TotpSecret, code, time.GetUtcNow(), null) is not { } step)
        {
            await credentials.RegisterFailureAsync(credential);
            return null;
        }

        credential.TwoFactorEnabled = true;
        credential.TotpLastStep = step;
        if (!(await credentials.UpdateAsync(credential)).Succeeded)
        {
            return null;
        }

        return await ReplaceRecoveryCodesAsync(credential.AccountId, cancellationToken);
    }

    /// <summary>Verifies a TOTP code or a recovery code. Wrong codes count towards the lockout; the right one clears it.</summary>
    public async Task<bool> VerifyAsync(ApplicationCredential credential, string? code, CancellationToken cancellationToken = default)
    {
        if (!credential.TwoFactorEnabled || credential.TotpSecret is null)
        {
            return false;
        }

        if (Totp.Verify(credential.TotpSecret, code, time.GetUtcNow(), credential.TotpLastStep) is { } step)
        {
            credential.TotpLastStep = step;
            // Concurrent use of the same code: the concurrency stamp lets only one request win.
            if ((await credentials.UpdateAsync(credential)).Succeeded)
            {
                await credentials.ResetFailuresAsync(credential);
                return true;
            }
        }
        else if (RecoveryCodes.Normalise(code) is { } recovery && await ConsumeRecoveryCodeAsync(credential.AccountId, recovery, cancellationToken))
        {
            await credentials.ResetFailuresAsync(credential);
            return true;
        }

        await credentials.RegisterFailureAsync(credential);
        return false;
    }

    /// <summary>Turns 2FA off: forgets the secret and the recovery codes.</summary>
    public async Task<bool> DisableAsync(ApplicationCredential credential, CancellationToken cancellationToken = default)
    {
        credential.TwoFactorEnabled = false;
        credential.TotpSecret = null;
        credential.TotpLastStep = null;
        if (!(await credentials.UpdateAsync(credential)).Succeeded)
        {
            return false;
        }

        await db.RecoveryCodes.Where(r => r.AccountId == credential.AccountId).ExecuteDeleteAsync(cancellationToken);
        return true;
    }

    public Task<int> RemainingRecoveryCodesAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        db.RecoveryCodes.CountAsync(r => r.AccountId == accountId && r.UsedAt == null, cancellationToken);

    /// <summary>Deletes the old codes and creates <see cref="RecoveryCodes.Count"/> new ones; the plain values are only returned here.</summary>
    public async Task<string[]> ReplaceRecoveryCodesAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        await db.RecoveryCodes.Where(r => r.AccountId == accountId).ExecuteDeleteAsync(cancellationToken);
        var now = time.GetUtcNow();
        var codes = new string[RecoveryCodes.Count];
        for (var i = 0; i < codes.Length; i++)
        {
            codes[i] = RecoveryCodes.Generate();
            db.RecoveryCodes.Add(new RecoveryCode
            {
                Id = Guid.CreateVersion7(),
                AccountId = accountId,
                CodeHash = RecoveryCodes.Hash(RecoveryCodes.Normalise(codes[i])!),
                CreatedAt = now,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        return codes;
    }

    private async Task<bool> ConsumeRecoveryCodeAsync(Guid accountId, string normalised, CancellationToken cancellationToken)
    {
        var hash = RecoveryCodes.Hash(normalised);
        var now = time.GetUtcNow();
        return await db.RecoveryCodes
            .Where(r => r.AccountId == accountId && r.CodeHash == hash && r.UsedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.UsedAt, now), cancellationToken) > 0;
    }
}

/// <summary>
/// Short-lived (5 min) ticket between the password step and the code step of a 2FA login. It is a data-protection payload (authenticated
/// and encrypted), bound to the credential's security stamp, so a password change or "close all sessions" voids it. It proves the password
/// was correct; it does not sign anyone in.
/// </summary>
internal sealed class LoginTicketService(IDataProtectionProvider provider)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly ITimeLimitedDataProtector _protector = provider.CreateProtector("Ams.Identity.login-2fa-ticket").ToTimeLimitedDataProtector();

    internal sealed record Payload(Guid CredentialId, string Stamp, bool RememberMe, string ReturnUrl);

    public string Create(ApplicationCredential credential, bool rememberMe, string returnUrl) =>
        _protector.Protect($"{credential.Id:N}|{credential.SecurityStamp}|{(rememberMe ? 1 : 0)}|{returnUrl}", Lifetime);

    public Payload? Read(string? ticket)
    {
        if (string.IsNullOrWhiteSpace(ticket) || ticket.Length > 1000)
        {
            return null;
        }

        try
        {
            var parts = _protector.Unprotect(ticket).Split('|', 4);
            return parts.Length == 4 && Guid.TryParseExact(parts[0], "N", out var id) ? new Payload(id, parts[1], parts[2] == "1", parts[3]) : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}
