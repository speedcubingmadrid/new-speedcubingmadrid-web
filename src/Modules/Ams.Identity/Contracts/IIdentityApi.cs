namespace Ams.Identity.Contracts;

/// <summary>Data needed to create an account with e-mail/password credentials. The caller verifies ALTCHA first.</summary>
public sealed record RegisterAccountRequest(string FirstName, string LastName, string Email, string Password, bool RememberMe = false);

public enum RegisterOutcome
{
    /// <summary>Account and credentials created (confirmation mail queued; signed in when requested).</summary>
    Created,

    /// <summary>The e-mail already has an account. A notice was mailed to it; nobody is signed in (Q-001).</summary>
    EmailAlreadyRegistered,

    /// <summary>Validation failed; see <see cref="RegisterAccountResult.Errors"/>.</summary>
    Invalid,

    /// <summary>WCA sign-up: this browser has no pending WCA sign-up (more than 30 minutes, or already used).</summary>
    WcaSignupExpired,

    /// <summary>WCA sign-up refused; <see cref="RegisterAccountResult.ErrorCode"/> says why (<c>wca_id_taken</c>, ...).</summary>
    WcaConflict,
}

/// <param name="Outcome">What happened.</param>
/// <param name="AccountId">Id of the new account (only when <see cref="RegisterOutcome.Created"/>).</param>
/// <param name="Errors">Stable error codes per camel-case field name (<c>email_invalid</c>, <c>PasswordBreached</c>, ...).</param>
/// <param name="ErrorCode">Problem code of <see cref="RegisterOutcome.WcaConflict"/>.</param>
public sealed record RegisterAccountResult(
    RegisterOutcome Outcome,
    Guid? AccountId = null,
    IReadOnlyDictionary<string, string[]>? Errors = null,
    string? ErrorCode = null);

/// <summary>Data of a sign-up with the WCA: no password (the account signs in with the WCA).</summary>
public sealed record WcaRegisterRequest(string FirstName, string LastName, string Email);

/// <summary>Public surface of the Identity module (queries/commands other modules may call).</summary>
public interface IIdentityApi
{
    /// <summary>
    /// Registers an account. With <paramref name="signIn"/> the new account is signed in on the current HTTP request (cookie
    /// session), which the join flow uses. Must run inside an HTTP request when <paramref name="signIn"/> is true.
    /// </summary>
    Task<RegisterAccountResult> RegisterAsync(RegisterAccountRequest request, bool signIn, CancellationToken cancellationToken = default);

    /// <summary>
    /// Validates the registration data (names, e-mail, password policy including the breached-password check) without creating
    /// anything. Empty when valid; otherwise stable error codes per camel-case field, same as <see cref="RegisterAsync"/>.
    /// </summary>
    Task<IReadOnlyDictionary<string, string[]>> ValidateRegistrationAsync(RegisterAccountRequest request, CancellationToken cancellationToken = default);

    /// <summary>Validates the names and e-mail of a WCA sign-up (no password). Empty when valid.</summary>
    Task<IReadOnlyDictionary<string, string[]>> ValidateWcaRegistrationAsync(WcaRegisterRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates the account of the WCA sign-up pending in the current HTTP request's browser (the protected cookie set by the WCA
    /// callback), linked to that WCA account and without password. Same answer for a new and an existing e-mail (Q-001); must run
    /// inside an HTTP request.
    /// </summary>
    Task<RegisterAccountResult> RegisterWithWcaAsync(WcaRegisterRequest request, CancellationToken cancellationToken = default);

    /// <summary>Age facts of an account (Madrid calendar date), or null when the account does not exist or has no birth date yet.</summary>
    Task<AccountAge?> GetAgeAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores the birth date of an account that has none yet (the date is set once; changing it later is a board action).
    /// Returns <see cref="SetBirthDateOutcome.Unchanged"/> when the same date is already stored.
    /// </summary>
    Task<SetBirthDateOutcome> SetBirthDateAsync(Guid accountId, DateOnly birthDate, CancellationToken cancellationToken = default);

    /// <summary>Name and e-mail of an account (login e-mail when there is no contact e-mail), or null when it does not exist. Used to create the Stripe customer.</summary>
    Task<AccountContact?> GetContactAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>Facts needed to address transactional mails (membership e-mails, M3.9), or null when the account does not exist.</summary>
    Task<AccountMailInfo?> GetMailInfoAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// A fresh e-mail confirmation link (the previous unused ones are voided; valid 1 h), or null when the login e-mail is
    /// already confirmed or the account has no credentials. The link contains the token: never log it.
    /// </summary>
    Task<string?> CreateEmailConfirmationLinkAsync(Guid accountId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Admin read model of several accounts at once (name, username, login e-mail, WCA ID, age facts). Unknown or deleted ids are
    /// absent from the result. Personal data: for the admin API only, never log it.
    /// </summary>
    Task<IReadOnlyDictionary<Guid, PersonSummary>> GetPeopleAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken ct = default);

    /// <summary>Every live account with a WCA ID (League, phase 2): account id to WCA ID. No personal data beyond the public WCA ID.</summary>
    Task<IReadOnlyDictionary<Guid, string>> GetWcaIdsAsync(CancellationToken ct = default);

    /// <summary>
    /// Every live account without a WCA ID (League, PR 5b): account id to whether a WCA account is linked (it is waiting for
    /// the WCA to assign the ID; <c>wca-id-check</c> picks it up) or not (the person has to link it).
    /// </summary>
    Task<IReadOnlyDictionary<Guid, bool>> GetAccountsWithoutWcaIdAsync(CancellationToken ct = default);
}

/// <summary>Identity facts of a person for admin lists. <see cref="Email"/> is the login e-mail. Personal data: never log it.</summary>
public sealed record PersonSummary(
    Guid AccountId,
    [property: Ams.SharedKernel.Security.Sensitive] string FirstName,
    [property: Ams.SharedKernel.Security.Sensitive] string LastName,
    string Username,
    [property: Ams.SharedKernel.Security.Sensitive] string Email,
    string? WcaId,
    AccountAge? Age);

/// <summary>
/// Addressing facts of an account. <see cref="HasOwnAccess"/>: the person can sign in themselves (has credentials), which is
/// what "own access" means for the recipient rule of the membership e-mails. <see cref="GuardianEmails"/>: login e-mails of
/// the active guardians (guardianships, phase 1b) that have their own sign-in; empty when nobody tutors the account.
/// Personal data: never log it.
/// </summary>
public sealed record AccountMailInfo(
    [property: Ams.SharedKernel.Security.Sensitive] string FirstName,
    [property: Ams.SharedKernel.Security.Sensitive] string? Email,
    bool HasOwnAccess,
    bool EmailConfirmed,
    [property: Ams.SharedKernel.Security.Sensitive] IReadOnlyList<string>? GuardianEmails = null);

/// <summary>Name and e-mail of an account. Personal data: never log it.</summary>
public sealed record AccountContact(
    [property: Ams.SharedKernel.Security.Sensitive] string FirstName,
    [property: Ams.SharedKernel.Security.Sensitive] string LastName,
    [property: Ams.SharedKernel.Security.Sensitive] string? Email);

public enum SetBirthDateOutcome
{
    /// <summary>The date was stored.</summary>
    Set,

    /// <summary>The same date was already stored.</summary>
    Unchanged,

    /// <summary>A different birth date is already stored; it cannot be changed through the API.</summary>
    Locked,

    /// <summary>The date is outside 1900-01-01..today (Madrid).</summary>
    OutOfRange,

    /// <summary>No such account.</summary>
    NotFound,
}
