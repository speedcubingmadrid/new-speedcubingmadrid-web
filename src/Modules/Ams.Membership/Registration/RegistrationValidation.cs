using System.Globalization;
using Ams.Identity.Contracts;
using Ams.Membership.Contracts;
using Ams.Membership.Domain;

namespace Ams.Membership.Registration;

/// <summary>
/// Pure validation of the membership part of the combined registration (<c>POST /api/membership/register</c>): birth date,
/// guardian (only when the person is under 18) and the consent answers. Errors are stable codes per field; guardian fields
/// are prefixed (<c>guardian.fullName</c>, ...) because the top-level <c>email</c> belongs to the account.
/// </summary>
internal static class RegistrationValidation
{
    private static readonly TimeZoneInfo Madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");

    private static readonly DateOnly MinBirthDate = new(1900, 1, 1);

    public static DateOnly MadridToday(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.GetUtcNow(), Madrid).DateTime);
    }

    /// <summary>Parses <c>yyyy-MM-dd</c> and checks 1900-01-01..today (Madrid).</summary>
    public static DateOnly? BirthDate(string? input, TimeProvider time, IDictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            errors["birthDate"] = ["birth_date_required"];
            return null;
        }

        if (!DateOnly.TryParseExact(input.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
        {
            errors["birthDate"] = ["birth_date_invalid"];
            return null;
        }

        if (date < MinBirthDate)
        {
            errors["birthDate"] = ["birth_date_too_old"];
            return null;
        }

        if (date > MadridToday(time))
        {
            errors["birthDate"] = ["birth_date_future"];
            return null;
        }

        return date;
    }

    /// <summary>The person's own NIF: required from 18, optional (validated when given) below.</summary>
    public static string? Nif(AccountAge age, string? input, IDictionary<string, string[]> errors)
    {
        ArgumentNullException.ThrowIfNull(age);
        return ProfileValidation.Nif(input, "nif", "nif_required", "nif_invalid", errors, required: ConsentPolicy.NifRequired(age));
    }

    /// <summary>
    /// Guardian data is required below 18 and ignored (returns null, no error) for adults. Field names get the
    /// <c>guardian.</c> prefix.
    /// </summary>
    public static GuardianData? Guardian(AccountAge age, GuardianData? input, IDictionary<string, string[]> errors)
    {
        ArgumentNullException.ThrowIfNull(age);
        if (!ConsentPolicy.GuardianDataRequired(age))
        {
            return null;
        }

        if (input is null)
        {
            errors["guardian"] = ["guardian_data_required"];
            return null;
        }

        var clean = ProfileValidation.Guardian(input, out var guardianErrors);
        foreach (var (field, codes) in guardianErrors)
        {
            errors["guardian." + field] = codes;
        }

        return clean;
    }

    /// <summary>
    /// Checks the answers (known types, current text version, no duplicates) and that the mandatory consent is granted.
    /// Codes under <c>consents</c>: <c>consents_required</c>, <c>consent_type_unknown</c>, <c>text_version_stale</c>,
    /// <c>consent_duplicate</c>, <c>data_processing_required</c>.
    /// </summary>
    public static IReadOnlyList<ConsentAnswer>? Consents(IReadOnlyList<ConsentAnswer>? answers, IDictionary<string, string[]> errors)
    {
        if (answers is null || answers.Count == 0)
        {
            errors["consents"] = ["consents_required"];
            return null;
        }

        var codes = new List<string>();
        foreach (var answer in answers)
        {
            if (answer is null || !ConsentTypes.IsKnown(answer.Type))
            {
                codes.Add("consent_type_unknown");
            }
            else if (answer.TextVersion != ConsentTypes.CurrentVersion)
            {
                codes.Add("text_version_stale");
            }
        }

        if (codes.Count == 0 && answers.GroupBy(a => a.Type).Any(g => g.Count() > 1))
        {
            codes.Add("consent_duplicate");
        }

        if (codes.Count == 0 && !answers.Any(a => a.Type == ConsentTypes.DataProcessing && a.Granted))
        {
            codes.Add("data_processing_required");
        }

        if (codes.Count > 0)
        {
            errors["consents"] = [.. codes.Distinct()];
            return null;
        }

        return answers;
    }
}
