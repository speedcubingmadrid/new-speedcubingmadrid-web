using Ams.Identity.Contracts;
using Ams.Membership.Contracts;
using Ams.Membership.Registration;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Membership.Tests;

public class RegistrationValidationTests
{
    private static readonly FakeTimeProvider Time = new(new DateTimeOffset(2026, 6, 15, 10, 0, 0, TimeSpan.Zero));

    private static readonly GuardianData ValidGuardian = new("Marta Gómez Ruiz", "12345678Z", "marta@example.test", null);

    [Theory]
    [InlineData("2000-01-31", null)]
    [InlineData(null, "birth_date_required")]
    [InlineData("31/01/2000", "birth_date_invalid")]
    [InlineData("1899-12-31", "birth_date_too_old")]
    [InlineData("2026-06-16", "birth_date_future")]
    public void Birth_date_is_parsed_and_range_checked(string? input, string? code)
    {
        var errors = new Dictionary<string, string[]>();
        var date = RegistrationValidation.BirthDate(input, Time, errors);

        if (code is null)
        {
            Assert.NotNull(date);
            Assert.Empty(errors);
        }
        else
        {
            Assert.Null(date);
            Assert.Equal([code], errors["birthDate"]);
        }
    }

    [Fact]
    public void Today_in_Madrid_is_accepted_late_at_night_utc()
    {
        var late = new FakeTimeProvider(new DateTimeOffset(2026, 6, 15, 22, 30, 0, TimeSpan.Zero)); // already 16 June in Madrid
        var errors = new Dictionary<string, string[]>();

        Assert.NotNull(RegistrationValidation.BirthDate("2026-06-16", late, errors));
    }

    [Fact]
    public void Guardian_is_required_for_minors_and_ignored_for_adults()
    {
        var minor = AgeRules.Describe(new DateOnly(2010, 1, 1), Time);
        var adult = AgeRules.Describe(new DateOnly(2000, 1, 1), Time);

        var missing = new Dictionary<string, string[]>();
        Assert.Null(RegistrationValidation.Guardian(minor, null, missing));
        Assert.Equal(["guardian_data_required"], missing["guardian"]);

        var ok = new Dictionary<string, string[]>();
        Assert.NotNull(RegistrationValidation.Guardian(minor, ValidGuardian, ok));
        Assert.Empty(ok);

        var ignored = new Dictionary<string, string[]>();
        Assert.Null(RegistrationValidation.Guardian(adult, ValidGuardian, ignored));
        Assert.Empty(ignored);
    }

    [Fact]
    public void Guardian_field_errors_are_prefixed()
    {
        var minor = AgeRules.Describe(new DateOnly(2010, 1, 1), Time);
        var errors = new Dictionary<string, string[]>();

        RegistrationValidation.Guardian(minor, new GuardianData("Marta", "bad", "nope", null), errors);

        Assert.Equal(["guardian_name_incomplete"], errors["guardian.fullName"]);
        Assert.Equal(["guardian_nif_invalid"], errors["guardian.nif"]);
        Assert.Equal(["guardian_email_invalid"], errors["guardian.email"]);
    }

    [Fact]
    public void Consents_need_current_versions_and_data_processing()
    {
        static ConsentAnswer[] Answers(bool dp, string version = "v1") => [new("data_processing", dp, version), new("telegram", false, version)];

        var ok = new Dictionary<string, string[]>();
        Assert.NotNull(RegistrationValidation.Consents(Answers(true), ok));
        Assert.Empty(ok);

        AssertCode(Answers(false), "data_processing_required");
        AssertCode(Answers(true, "v0"), "text_version_stale");
        AssertCode([new("nope", true, "v1")], "consent_type_unknown");
        AssertCode([new("data_processing", true, "v1"), new("data_processing", true, "v1")], "consent_duplicate");
        AssertCode([], "consents_required");

        static void AssertCode(IReadOnlyList<ConsentAnswer> answers, string code)
        {
            var errors = new Dictionary<string, string[]>();
            Assert.Null(RegistrationValidation.Consents(answers, errors));
            Assert.Equal([code], errors["consents"]);
        }
    }
}
