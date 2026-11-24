using System.Text.RegularExpressions;
using FluentValidation;

namespace Ams.Identity.Domain;

/// <summary>Reusable FluentValidation rules for account data. Messages are codes; the UI maps them to Spanish text.</summary>
internal static partial class IdentityRules
{
    public const int NameMaxLength = 60;
    public const int EmailMaxLength = 254;
    public const int PasswordMinLength = 12;
    public const int PasswordMaxLength = 128;
    public static readonly DateOnly MinBirthDate = new(1900, 1, 1);

    [GeneratedRegex(@"^\p{L}[\p{L}\p{M} '’\-]*$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^[^@\s]+@[^@\s.]+(\.[^@\s.]+)+$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 200)]
    private static partial Regex EmailPattern();

    /// <summary>Trim + lower-case; the form stored and compared everywhere.</summary>
    public static string NormalizeEmail(string? email) => (email ?? string.Empty).Trim().ToLowerInvariant();

    public static IRuleBuilderOptions<T, string> PersonName<T>(this IRuleBuilder<T, string> rule) =>
        rule.Must(v => !string.IsNullOrWhiteSpace(v)).WithErrorCode("name_required").WithMessage("name_required")
            .Must(v => v is null || v.Trim().Length <= NameMaxLength).WithErrorCode("name_too_long").WithMessage("name_too_long")
            .Must(v => string.IsNullOrWhiteSpace(v) || NamePattern().IsMatch(v.Trim())).WithErrorCode("name_invalid").WithMessage("name_invalid");

    public static IRuleBuilderOptions<T, DateOnly> BirthDate<T>(this IRuleBuilder<T, DateOnly> rule, TimeProvider timeProvider) =>
        rule.Must(d => d >= MinBirthDate).WithErrorCode("birth_date_too_old").WithMessage("birth_date_too_old")
            .Must(d => d <= MadridClock.Today(timeProvider)).WithErrorCode("birth_date_future").WithMessage("birth_date_future");

    public static IRuleBuilderOptions<T, string> Email<T>(this IRuleBuilder<T, string> rule) =>
        rule.Must(v => !string.IsNullOrWhiteSpace(v)).WithErrorCode("email_required").WithMessage("email_required")
            .Must(v => NormalizeEmail(v).Length <= EmailMaxLength).WithErrorCode("email_too_long").WithMessage("email_too_long")
            .Must(v => string.IsNullOrWhiteSpace(v) || IsEmailShape(NormalizeEmail(v))).WithErrorCode("email_invalid").WithMessage("email_invalid");

    public static IRuleBuilderOptions<T, string> Password<T>(this IRuleBuilder<T, string> rule) =>
        rule.Must(v => !string.IsNullOrEmpty(v)).WithErrorCode("password_required").WithMessage("password_required")
            .Must(v => string.IsNullOrEmpty(v) || v.Length >= PasswordMinLength).WithErrorCode("password_too_short").WithMessage("password_too_short")
            .Must(v => v is null || v.Length <= PasswordMaxLength).WithErrorCode("password_too_long").WithMessage("password_too_long");

    private static bool IsEmailShape(string email)
    {
        var at = email.IndexOf('@', StringComparison.Ordinal);
        return at is > 0 and <= 64 && EmailPattern().IsMatch(email);
    }
}

internal sealed class PersonNameValidator : AbstractValidator<string>
{
    public PersonNameValidator() => RuleFor(x => x).PersonName();
}

internal sealed class BirthDateValidator : AbstractValidator<DateOnly>
{
    public BirthDateValidator(TimeProvider timeProvider) => RuleFor(x => x).BirthDate(timeProvider);
}

internal sealed class ContactEmailValidator : AbstractValidator<string>
{
    public ContactEmailValidator() => RuleFor(x => x).Email();
}

internal sealed class PasswordValidator : AbstractValidator<string>
{
    public PasswordValidator() => RuleFor(x => x).Password();
}
