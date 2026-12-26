using Ams.Identity.Contracts;
using Ams.Membership.Contracts;
using Microsoft.Extensions.Logging;

namespace Ams.Membership.Registration;

/// <summary>The validated membership data to store for a freshly created account.</summary>
internal sealed record RegistrationPlan(DateOnly BirthDate, string? Nif, GuardianData? Guardian, IReadOnlyList<ConsentAnswer> Consents);

/// <summary>Creates the account through Identity and, only when it was created, stores the membership data for it.</summary>
internal sealed partial class RegistrationOrchestrator(
    IIdentityApi identity,
    IMembershipApi membership,
    TimeProvider time,
    ILogger<RegistrationOrchestrator> logger)
{
    /// <summary>Validates the membership part; adds codes to <paramref name="errors"/>. Null when anything is invalid.</summary>
    public RegistrationPlan? Plan(string? birthDate, string? nif, GuardianData? guardian, IReadOnlyList<ConsentAnswer>? consents, IDictionary<string, string[]> errors)
    {
        var date = RegistrationValidation.BirthDate(birthDate, time, errors);
        GuardianData? cleanGuardian = null;
        string? cleanNif = null;
        if (date is { } d)
        {
            var age = AgeRules.Describe(d, time);
            cleanNif = RegistrationValidation.Nif(age, nif, errors);
            cleanGuardian = RegistrationValidation.Guardian(age, guardian, errors);
        }

        var cleanConsents = RegistrationValidation.Consents(consents, errors);
        return errors.Count > 0 || date is null || cleanConsents is null ? null : new RegistrationPlan(date.Value, cleanNif, cleanGuardian, cleanConsents);
    }

    /// <summary>
    /// Registers the account; when (and only when) it was created, stores birth date, guardian and consents. A failure after the
    /// account exists is logged without values and swallowed: the profile alert asks the user to complete the data later.
    /// </summary>
    public Task<RegisterAccountResult> RegisterAsync(RegisterAccountRequest request, RegistrationPlan plan, CancellationToken cancellationToken) =>
        RegisterAsync(ct => identity.RegisterAsync(request, signIn: false, ct), plan, cancellationToken);

    /// <summary>Same, for a sign-up with the WCA (no password; the account is linked to the pending WCA account).</summary>
    public Task<RegisterAccountResult> RegisterWithWcaAsync(WcaRegisterRequest request, RegistrationPlan plan, CancellationToken cancellationToken) =>
        RegisterAsync(ct => identity.RegisterWithWcaAsync(request, ct), plan, cancellationToken);

    private async Task<RegisterAccountResult> RegisterAsync(Func<CancellationToken, Task<RegisterAccountResult>> create, RegistrationPlan plan, CancellationToken cancellationToken)
    {
        var result = await create(cancellationToken);
        if (result is not { Outcome: RegisterOutcome.Created, AccountId: { } accountId })
        {
            return result; // existing e-mail (Q-001), or a refused WCA sign-up: nothing else is written
        }

        await SaveProfileAsync(accountId, plan, cancellationToken);
        return result;
    }

    private async Task SaveProfileAsync(Guid accountId, RegistrationPlan plan, CancellationToken cancellationToken)
    {

        try
        {
            var birth = await identity.SetBirthDateAsync(accountId, plan.BirthDate, cancellationToken);
            if (birth is not (SetBirthDateOutcome.Set or SetBirthDateOutcome.Unchanged))
            {
                LogStepFailed(accountId, "birth_date", birth.ToString());
                return;
            }

            if (plan.Nif is not null)
            {
                var nifSaved = await membership.SetNifAsync(accountId, plan.Nif, cancellationToken);
                if (!nifSaved.Succeeded)
                {
                    LogStepFailed(accountId, "nif", string.Join(',', nifSaved.Errors?.Keys ?? []));
                    return;
                }
            }

            if (plan.Guardian is not null)
            {
                var saved = await membership.SaveGuardianDataAsync(accountId, plan.Guardian, cancellationToken);
                if (!saved.Succeeded)
                {
                    LogStepFailed(accountId, "guardian", string.Join(',', saved.Errors?.Keys ?? []));
                    return;
                }
            }

            // The new account answers (under 14: as the guardian operating it, Q-015).
            var consents = await membership.SetConsentsAsync(accountId, accountId, plan.Consents, cancellationToken);
            if (!consents.Succeeded)
            {
                LogStepFailed(accountId, "consents", string.Join(',', consents.Errors?.Keys ?? []));
            }
        }
#pragma warning disable CA1031 // The account exists already: the caller must still get the generic answer; the profile alert recovers.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            LogStepException(ex, accountId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Registration of account {AccountId}: saving {Step} failed ({Detail}); the profile alert will ask the user to complete it.")]
    private partial void LogStepFailed(Guid accountId, string step, string detail);

    [LoggerMessage(Level = LogLevel.Error, Message = "Registration of account {AccountId}: saving membership data threw; the profile alert will ask the user to complete it.")]
    private partial void LogStepException(Exception exception, Guid accountId);
}
