using Ams.Identity.Contracts;

namespace Ams.Membership.Domain;

/// <summary>
/// Age-dependent rules for consents, guardian data and profile completeness (spec "MVP: datos y validaciones").
/// Pure: ages come from <see cref="AgeRules"/>.
/// </summary>
internal static class ConsentPolicy
{
    /// <summary>A person under 14 cannot consent: a guardian does (art. 7 LOPDGDD). 14-17 consent themselves.</summary>
    public static bool ConsentGivenByGuardian(AccountAge age) => age.IsUnder14;

    /// <summary>Guardian data is mandatory below 18 (the guardian authorises the membership).</summary>
    public static bool GuardianDataRequired(AccountAge age) => age.IsMinor;

    /// <summary>
    /// Whether consents can be answered now. Returns a (field, code) error otherwise:
    /// birth date unknown (age rules cannot be applied) or person under 14 without the guardian who answers for them.
    /// </summary>
    public static (string Field, string Code)? CannotAnswer(AccountAge? age, bool hasGuardianData)
    {
        if (age is null)
        {
            return ("birthDate", "birth_date_required");
        }

        return age.IsUnder14 && !hasGuardianData ? ("guardian", "guardian_data_required") : null;
    }

    /// <summary>At 18 the member must choose keep|delete while guardian data is still stored and no choice was made.</summary>
    public static bool GuardianDecisionPending(AccountAge? age, bool hasGuardianData, bool keepChosen) =>
        age is { IsMinor: false } && hasGuardianData && !keepChosen;

    /// <summary>
    /// A profile is complete (ready to join) when the birth date is known, a minor has guardian data, and the mandatory
    /// data-processing consent is currently granted. NIF and phone are optional for adults.
    /// </summary>
    public static bool ProfileComplete(AccountAge? age, bool hasGuardianData, bool dataProcessingGranted) =>
        age is not null && (!GuardianDataRequired(age) || hasGuardianData) && dataProcessingGranted;
}
