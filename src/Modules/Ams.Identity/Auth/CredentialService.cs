using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using FluentValidation;
using FluentValidation.Results;
using Microsoft.AspNetCore.Identity;

namespace Ams.Identity.Auth;

/// <summary>Password and lookup helpers over <see cref="UserManager{TUser}"/> (always by user name = login e-mail, D-020).</summary>
internal sealed class CredentialService(UserManager<ApplicationCredential> users, IPasswordHasher<ApplicationCredential> hasher)
{
    public Task<ApplicationCredential?> FindByEmailAsync(string email) => users.FindByNameAsync(IdentityRules.NormalizeEmail(email));

    /// <summary>Runs every registered password validator (length, HIBP, ...) and returns the error codes.</summary>
    public async Task<string[]> ValidatePasswordAsync(string password)
    {
        var probe = new ApplicationCredential();
        var codes = new List<string>();
        foreach (var validator in users.PasswordValidators)
        {
            var result = await validator.ValidateAsync(users, probe, password);
            codes.AddRange(result.Errors.Select(e => e.Code));
        }

        return [.. codes.Distinct()];
    }

    public string Hash(ApplicationCredential credential, string password) => hasher.HashPassword(credential, password);

    /// <summary>Spends the same CPU as a real password check, so unknown e-mails are not distinguishable by timing.</summary>
    public void BurnPasswordCheck(string? password) => hasher.HashPassword(new ApplicationCredential(), password ?? string.Empty);

    /// <summary>Stores a new password hash, rotates the security stamp (invalidates every cookie) and clears the lockout.</summary>
    public async Task<IdentityResult> SetPasswordAsync(ApplicationCredential credential, string newPassword)
    {
        credential.PasswordHash = hasher.HashPassword(credential, newPassword);
        credential.SecurityStamp = Guid.NewGuid().ToString("N");
        credential.AccessFailedCount = 0;
        credential.LockoutEnd = null;
        return await users.UpdateAsync(credential);
    }

    /// <summary>Rotates the security stamp: every cookie of the account stops validating.</summary>
    public Task<IdentityResult> RotateSecurityStampAsync(ApplicationCredential credential)
    {
        credential.SecurityStamp = Guid.NewGuid().ToString("N");
        return users.UpdateAsync(credential);
    }

    public Task<IdentityResult> UpdateAsync(ApplicationCredential credential) => users.UpdateAsync(credential);

    public Task<bool> CheckPasswordAsync(ApplicationCredential credential, string password) => users.CheckPasswordAsync(credential, password);

    public Task<bool> IsLockedOutAsync(ApplicationCredential credential) => users.IsLockedOutAsync(credential);

    public Task<IdentityResult> RegisterFailureAsync(ApplicationCredential credential) => users.AccessFailedAsync(credential);

    public Task<IdentityResult> ResetFailuresAsync(ApplicationCredential credential) => users.ResetAccessFailedCountAsync(credential);

    /// <summary>Changes the login e-mail (user name); rotates the security stamp.</summary>
    public Task<IdentityResult> SetEmailAsync(ApplicationCredential credential, string newEmail) => users.SetUserNameAsync(credential, newEmail);

    public Task<IdentityResult> CreateAsync(ApplicationCredential credential) => users.CreateAsync(credential);

    /// <summary>Field name (camel case) to error codes.</summary>
    public static Dictionary<string, string[]> ToErrors(ValidationResult result) =>
        result.Errors
            .GroupBy(e => char.ToLowerInvariant(e.PropertyName[0]) + e.PropertyName[1..])
            .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).Distinct().ToArray());
}

internal sealed class RegisterAccountValidator : AbstractValidator<Contracts.RegisterAccountRequest>
{
    public RegisterAccountValidator()
    {
        RuleFor(x => x.FirstName).PersonName();
        RuleFor(x => x.LastName).PersonName();
        RuleFor(x => x.Email).Email();
        RuleFor(x => x.Password).Password();
    }
}
