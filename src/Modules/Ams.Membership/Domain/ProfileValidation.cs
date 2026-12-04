using System.Text.RegularExpressions;
using Ams.Identity.Contracts;
using Ams.Membership.Contracts;

namespace Ams.Membership.Domain;

/// <summary>Validation of profile and guardian input. Errors are stable codes per camel-case field (the UI maps them to Spanish).</summary>
internal static partial class ProfileValidation
{
    public const int FullNameMaxLength = 120;
    public const int PhoneMaxLength = 20;

    [GeneratedRegex(@"^\p{L}[\p{L}\p{M} '’\-]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^[+(]?[0-9][0-9 ()\-.]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex PhonePattern();

    /// <summary>Blank becomes null; otherwise validated DNI/NIE normalised (upper case, no separators).</summary>
    public static string? Nif(string? input, string field, string requiredCode, string invalidCode, IDictionary<string, string[]> errors, bool required)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            if (required)
            {
                errors[field] = [requiredCode];
            }

            return null;
        }

        if (!IdentityValidation.TryNormalizeNif(input, out var normalized))
        {
            errors[field] = [invalidCode];
            return null;
        }

        return normalized;
    }

    /// <summary>Blank becomes null; otherwise trimmed and checked (digits, spaces, <c>+ ( ) - .</c>; 6-20 characters, at least 6 digits).</summary>
    public static string? Phone(string? input, IDictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return null;
        }

        var phone = input.Trim();
        if (phone.Length > PhoneMaxLength || !PhonePattern().IsMatch(phone) || phone.Count(char.IsAsciiDigit) < 6)
        {
            errors["phone"] = ["phone_invalid"];
            return null;
        }

        return phone;
    }

    public static GuardianData? Guardian(GuardianData? input, out Dictionary<string, string[]> errors)
    {
        errors = [];
        if (input is null)
        {
            errors["body"] = ["body_required"];
            return null;
        }

        var name = (input.FullName ?? string.Empty).Trim();
        if (name.Length == 0)
        {
            errors["fullName"] = ["guardian_name_required"];
        }
        else if (name.Length > FullNameMaxLength || !NamePattern().IsMatch(name))
        {
            errors["fullName"] = ["guardian_name_invalid"];
        }
        else if (!name.Contains(' ', StringComparison.Ordinal))
        {
            // The spec asks for name and surnames.
            errors["fullName"] = ["guardian_name_incomplete"];
        }

        var nif = Nif(input.Nif, "nif", "guardian_nif_required", "guardian_nif_invalid", errors, required: true);

        string email = string.Empty;
        if (string.IsNullOrWhiteSpace(input.Email))
        {
            errors["email"] = ["guardian_email_required"];
        }
        else if (!IdentityValidation.TryNormalizeEmail(input.Email, out email))
        {
            errors["email"] = ["guardian_email_invalid"];
        }

        var phone = Phone(input.Phone, errors);
        if (errors.TryGetValue("phone", out var phoneError))
        {
            errors["phone"] = phoneError.Select(c => "guardian_" + c).ToArray();
        }

        return errors.Count > 0 ? null : new GuardianData(name, nif, email, phone);
    }
}
