using Ams.Identity.Contracts;
using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Ams.Identity.Auth;

/// <summary>
/// Account creation shared by <c>POST /api/auth/register</c> and the join flow (<see cref="IIdentityApi"/>). Registering
/// an e-mail that already exists behaves like a success for the caller (Q-001): same work (password hashed, one mail
/// queued), the existing owner gets a notice instead of a confirmation link.
/// </summary>
internal sealed class RegistrationService(
    IValidator<RegisterAccountRequest> validator,
    CredentialService credentials,
    UsernameAllocator usernames,
    IdentityDbContext db,
    EmailTokenService tokens,
    SignInService signInService,
    IdentityMailer mailer,
    AuthLinks links,
    TimeProvider time,
    IValidator<WcaRegisterRequest> wcaValidator,
    IHttpContextAccessor httpContextAccessor,
    WcaCookies wcaCookies,
    WcaAccountService wcaAccounts) : IIdentityApi
{
    public async Task<IReadOnlyDictionary<string, string[]>> ValidateWcaRegistrationAsync(WcaRegisterRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CredentialService.ToErrors(await wcaValidator.ValidateAsync(request, cancellationToken));
    }

    public async Task<RegisterAccountResult> RegisterWithWcaAsync(WcaRegisterRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var http = httpContextAccessor.HttpContext ?? throw new InvalidOperationException("A WCA sign-up needs the HTTP request.");
        if (wcaCookies.ReadSignup(http) is not { } signup)
        {
            return new RegisterAccountResult(RegisterOutcome.WcaSignupExpired);
        }

        var errors = await ValidateWcaRegistrationAsync(request, cancellationToken);
        if (errors.Count > 0)
        {
            return new RegisterAccountResult(RegisterOutcome.Invalid, Errors: errors);
        }

        var outcome = await wcaAccounts.RegisterAsync(signup, request.FirstName.Trim(), request.LastName.Trim(), IdentityRules.NormalizeEmail(request.Email), cancellationToken);
        WcaCookies.DeleteSignup(http);
        return outcome.Result switch
        {
            WcaRegisterResult.Created => new RegisterAccountResult(RegisterOutcome.Created, outcome.AccountId),
            WcaRegisterResult.PendingConfirmation => new RegisterAccountResult(RegisterOutcome.EmailAlreadyRegistered),
            _ => new RegisterAccountResult(RegisterOutcome.WcaConflict, ErrorCode: outcome.Error),
        };
    }

    public async Task<RegisterAccountResult> RegisterAsync(RegisterAccountRequest request, bool signIn, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var errors = await ValidateAsync(request, cancellationToken);
        if (errors.Count > 0)
        {
            return new RegisterAccountResult(RegisterOutcome.Invalid, Errors: errors);
        }

        var email = IdentityRules.NormalizeEmail(request.Email);
        var existing = await credentials.FindByEmailAsync(email);
        if (existing is not null)
        {
            await NotifyExistingAsync(existing, request.Password, cancellationToken);
            return new RegisterAccountResult(RegisterOutcome.EmailAlreadyRegistered);
        }

        var account = await usernames.CreateAccountAsync(request.FirstName.Trim(), request.LastName.Trim(), contactEmail: email, cancellationToken: cancellationToken);
        var credential = new ApplicationCredential
        {
            AccountId = account.Id,
            UserName = email,
            CreatedAt = time.GetUtcNow(),
        };
        credential.PasswordHash = credentials.Hash(credential, request.Password);
        var created = await credentials.CreateAsync(credential);
        if (!created.Succeeded)
        {
            // Lost a race for the same e-mail: remove the orphan account and answer as for an existing e-mail.
            db.ChangeTracker.Clear();
            await db.Accounts.Where(a => a.Id == account.Id).ExecuteDeleteAsync(cancellationToken);
            return new RegisterAccountResult(RegisterOutcome.EmailAlreadyRegistered);
        }

        var token = await tokens.IssueAsync(account.Id, EmailTokenPurpose.ConfirmEmail, cancellationToken: cancellationToken);
        mailer.Enqueue(IdentityEmails.ConfirmEmail(email, account.FirstName, links.ConfirmEmail(token), account.Id));

        if (signIn)
        {
            await signInService.SignInAsync(credential, request.RememberMe, cancellationToken);
        }

        return new RegisterAccountResult(RegisterOutcome.Created, account.Id);
    }

    public async Task<IReadOnlyDictionary<string, string[]>> ValidateRegistrationAsync(RegisterAccountRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return await ValidateAsync(request, cancellationToken);
    }

    private async Task<Dictionary<string, string[]>> ValidateAsync(RegisterAccountRequest request, CancellationToken cancellationToken)
    {
        var validation = await validator.ValidateAsync(request, cancellationToken);
        var errors = CredentialService.ToErrors(validation);
        if (validation.IsValid)
        {
            var passwordErrors = await credentials.ValidatePasswordAsync(request.Password);
            if (passwordErrors.Length > 0)
            {
                errors["password"] = passwordErrors;
            }
        }

        return errors;
    }

    private async Task NotifyExistingAsync(ApplicationCredential existing, string password, CancellationToken cancellationToken)
    {
        // Same cost as the creation path: one password hash.
        credentials.BurnPasswordCheck(password);
        var name = await db.Accounts.Where(a => a.Id == existing.AccountId).Select(a => a.FirstName).FirstOrDefaultAsync(cancellationToken);
        mailer.Enqueue(IdentityEmails.AlreadyRegistered(existing.UserName!, name, links.Login, links.Reset, existing.AccountId));
    }

    public async Task<AccountAge?> GetAgeAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var birthDate = await db.Accounts.AsNoTracking()
            .Where(a => a.Id == accountId && a.DeletedAt == null)
            .Select(a => a.BirthDate)
            .FirstOrDefaultAsync(cancellationToken);
        return birthDate is null ? null : AgeRules.Describe(birthDate.Value, time);
    }

    public async Task<IReadOnlyDictionary<Guid, PersonSummary>> GetPeopleAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(accountIds);
        if (accountIds.Count == 0)
        {
            return new Dictionary<Guid, PersonSummary>();
        }

        var ids = accountIds.Distinct().ToArray();
        var rows = await (
            from a in db.Accounts.AsNoTracking()
            where ids.Contains(a.Id) && a.DeletedAt == null
            join c in db.Credentials.AsNoTracking() on a.Id equals c.AccountId into cs
            from c in cs.DefaultIfEmpty()
            select new { a.Id, a.FirstName, a.LastName, a.Username, a.ContactEmail, Login = c == null ? null : c.UserName, a.WcaId, a.BirthDate })
            .ToListAsync(ct);
        return rows.ToDictionary(
            r => r.Id,
            r => new PersonSummary(
                r.Id,
                r.FirstName,
                r.LastName,
                r.Username,
                r.Login ?? r.ContactEmail ?? string.Empty,
                r.WcaId,
                r.BirthDate is { } birth ? AgeRules.Describe(birth, time) : null));
    }

    public async Task<IReadOnlyDictionary<Guid, string>> GetWcaIdsAsync(CancellationToken ct = default) =>
        await db.Accounts.AsNoTracking()
            .Where(a => a.DeletedAt == null && a.WcaId != null)
            .ToDictionaryAsync(a => a.Id, a => a.WcaId!, ct);

    public async Task<IReadOnlyDictionary<Guid, bool>> GetAccountsWithoutWcaIdAsync(CancellationToken ct = default) =>
        await db.Accounts.AsNoTracking()
            .Where(a => a.DeletedAt == null && a.WcaId == null)
            .ToDictionaryAsync(a => a.Id, a => a.WcaUserId != null, ct);

    public async Task<AccountContact?> GetContactAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId && a.DeletedAt == null, cancellationToken);
        if (account is null)
        {
            return null;
        }

        var email = account.ContactEmail
            ?? await db.Credentials.AsNoTracking().Where(c => c.AccountId == accountId).Select(c => c.UserName).FirstOrDefaultAsync(cancellationToken);
        return new AccountContact(account.FirstName, account.LastName, email);
    }

    public async Task<AccountMailInfo?> GetMailInfoAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == accountId && a.DeletedAt == null, cancellationToken);
        if (account is null)
        {
            return null;
        }

        var credential = await db.Credentials.AsNoTracking().FirstOrDefaultAsync(c => c.AccountId == accountId, cancellationToken);
        return new AccountMailInfo(
            account.FirstName,
            account.ContactEmail ?? credential?.UserName,
            credential is not null,
            credential?.EmailConfirmed == true,
            await Guardians.GuardianAudience.GuardianEmailsAsync(db, accountId, cancellationToken));
    }

    public async Task<string?> CreateEmailConfirmationLinkAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var credential = await db.Credentials.AsNoTracking().FirstOrDefaultAsync(c => c.AccountId == accountId, cancellationToken);
        if (credential is null || credential.EmailConfirmed)
        {
            return null;
        }

        var token = await tokens.IssueAsync(accountId, EmailTokenPurpose.ConfirmEmail, cancellationToken: cancellationToken);
        return links.ConfirmEmail(token);
    }

    public async Task<SetBirthDateOutcome> SetBirthDateAsync(Guid accountId, DateOnly birthDate, CancellationToken cancellationToken = default)
    {
        var account = await db.Accounts.FirstOrDefaultAsync(a => a.Id == accountId && a.DeletedAt == null, cancellationToken);
        if (account is null)
        {
            return SetBirthDateOutcome.NotFound;
        }

        if (birthDate < IdentityRules.MinBirthDate || birthDate > MadridClock.Today(time))
        {
            return SetBirthDateOutcome.OutOfRange;
        }

        if (account.BirthDate is { } existing)
        {
            return existing == birthDate ? SetBirthDateOutcome.Unchanged : SetBirthDateOutcome.Locked;
        }

        account.BirthDate = birthDate;
        await db.SaveChangesAsync(cancellationToken);
        return SetBirthDateOutcome.Set;
    }
}
