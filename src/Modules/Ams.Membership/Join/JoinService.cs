using Ams.Identity.Contracts;
using Ams.Membership.Contracts;
using Ams.Membership.Domain;
using Ams.Membership.Registration;
using Ams.Membership.Status;
using Microsoft.Extensions.Logging;

namespace Ams.Membership.Join;

internal enum JoinOutcome
{
    Ok,
    Invalid,
    AccountExists,
    AlreadyMember,
    ProfileIncomplete,
    ProviderUnavailable,
}

internal sealed record JoinResult(JoinOutcome Outcome, CheckoutResult? Checkout = null, IReadOnlyDictionary<string, string[]>? Errors = null);

/// <summary>
/// <c>POST /api/membership/join</c>: stores what is missing of the profile (creating the account first for anonymous
/// callers) and then opens the Checkout. Everything is validated before the first write.
/// </summary>
internal sealed partial class JoinService(
    IIdentityApi identity,
    IMembershipApi membership,
    RegistrationOrchestrator orchestrator,
    MembershipStateReader reader,
    CheckoutService checkout,
    TimeProvider time,
    ILogger<JoinService> logger)
{
    /// <param name="GivenBy">Who gives the consents: the account itself, or the guardian acting on a child's account.</param>
    private sealed record ProfileWrites(DateOnly? BirthDate, string? Nif, GuardianData? Guardian, IReadOnlyList<ConsentAnswer> Consents, Guid? GivenBy = null);

    /// <summary>Anonymous shape: creates the account and signs it in (cookie), stores the profile, opens the Checkout.</summary>
    public async Task<JoinResult> JoinAnonymousAsync(RegisterAccountRequest account, JoinBody body, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        foreach (var (field, codes) in await identity.ValidateRegistrationAsync(account, cancellationToken))
        {
            errors[field] = codes;
        }

        var plan = orchestrator.Plan(body.BirthDate, body.Nif, body.GuardianData(), body.ConsentAnswers(), errors);
        if (errors.Count > 0 || plan is null)
        {
            return new JoinResult(JoinOutcome.Invalid, Errors: errors);
        }

        var registered = await identity.RegisterAsync(account, signIn: true, cancellationToken);
        switch (registered)
        {
            case { Outcome: RegisterOutcome.Created, AccountId: { } accountId }:
                return await StoreThenCheckoutAsync(accountId, new ProfileWrites(plan.BirthDate, plan.Nif, plan.Guardian, plan.Consents), cancellationToken);
            case { Outcome: RegisterOutcome.EmailAlreadyRegistered }:
                return new JoinResult(JoinOutcome.AccountExists);
            default:
                return new JoinResult(JoinOutcome.Invalid, Errors: registered.Errors ?? new Dictionary<string, string[]>());
        }
    }

    /// <summary>
    /// Signed-in shape: fills the missing birth date / NIF / guardian, records the consents, opens the Checkout.
    /// <paramref name="actorAccountId"/> is the signed-in person: a guardian acting on a child's account ("Para un hijo")
    /// gives the consents and pays; the membership is the child's.
    /// </summary>
    public async Task<JoinResult> JoinSignedInAsync(Guid accountId, JoinBody body, CancellationToken cancellationToken, Guid? actorAccountId = null)
    {
        if ((await reader.ReadAsync(accountId, cancellationToken)).IsMember)
        {
            return new JoinResult(JoinOutcome.AlreadyMember);
        }

        var errors = new Dictionary<string, string[]>();
        var profile = await membership.GetProfileAsync(accountId, cancellationToken);
        var age = await identity.GetAgeAsync(accountId, cancellationToken);

        // A stored birth date is locked: whatever the body says is ignored.
        DateOnly? newBirthDate = null;
        if (age is null)
        {
            newBirthDate = RegistrationValidation.BirthDate(body.BirthDate, time, errors);
            age = newBirthDate is { } date ? AgeRules.Describe(date, time) : null;
        }

        // A stored NIF is kept; an adult without one must send it (minors may, optionally).
        string? newNif = null;
        if (age is not null && profile?.Nif is null)
        {
            newNif = RegistrationValidation.Nif(age, body.Nif, errors);
        }

        GuardianData? newGuardian = null;
        if (age is not null && ConsentPolicy.GuardianDataRequired(age) && profile?.Guardian is null)
        {
            newGuardian = RegistrationValidation.Guardian(age, body.GuardianData(), errors);
        }

        var consents = RegistrationValidation.Consents(body.ConsentAnswers(), errors);
        if (errors.Count > 0 || consents is null)
        {
            return new JoinResult(JoinOutcome.Invalid, Errors: errors);
        }

        return await StoreThenCheckoutAsync(accountId, new ProfileWrites(newBirthDate, newNif, newGuardian, consents, actorAccountId), cancellationToken);
    }

    private async Task<JoinResult> StoreThenCheckoutAsync(Guid accountId, ProfileWrites writes, CancellationToken cancellationToken)
    {
        if (!await StoreAsync(accountId, writes, cancellationToken))
        {
            return new JoinResult(JoinOutcome.ProfileIncomplete);
        }

        var result = await checkout.StartAsync(accountId, cancellationToken);
        return result.Outcome switch
        {
            CheckoutOutcome.Ok => new JoinResult(JoinOutcome.Ok, result),
            CheckoutOutcome.AlreadyMember => new JoinResult(JoinOutcome.AlreadyMember),
            CheckoutOutcome.ProfileIncomplete => new JoinResult(JoinOutcome.ProfileIncomplete),
            _ => new JoinResult(JoinOutcome.ProviderUnavailable),
        };
    }

    /// <summary>Writes birth date (when new), NIF (when new), guardian (when new) and consents (as the account itself, Q-015). False when a step fails.</summary>
    private async Task<bool> StoreAsync(Guid accountId, ProfileWrites writes, CancellationToken cancellationToken)
    {
        if (writes.BirthDate is { } date)
        {
            var outcome = await identity.SetBirthDateAsync(accountId, date, cancellationToken);
            if (outcome is not (SetBirthDateOutcome.Set or SetBirthDateOutcome.Unchanged))
            {
                LogStepFailed(accountId, "birth_date", outcome.ToString());
                return false;
            }
        }

        if (writes.Nif is not null)
        {
            var nifSaved = await membership.SetNifAsync(accountId, writes.Nif, cancellationToken);
            if (!nifSaved.Succeeded)
            {
                LogStepFailed(accountId, "nif", string.Join(',', nifSaved.Errors?.Keys ?? []));
                return false;
            }
        }

        if (writes.Guardian is not null)
        {
            var saved = await membership.SaveGuardianDataAsync(accountId, writes.Guardian, cancellationToken);
            if (!saved.Succeeded)
            {
                LogStepFailed(accountId, "guardian", string.Join(',', saved.Errors?.Keys ?? []));
                return false;
            }
        }

        var consents = await membership.SetConsentsAsync(accountId, writes.GivenBy ?? accountId, writes.Consents, cancellationToken);
        if (!consents.Succeeded)
        {
            LogStepFailed(accountId, "consents", string.Join(',', consents.Errors?.Keys ?? []));
            return false;
        }

        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Join of account {AccountId}: saving {Step} failed ({Detail}).")]
    private partial void LogStepFailed(Guid accountId, string step, string detail);
}
