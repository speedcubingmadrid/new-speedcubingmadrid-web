using Ams.Membership.Contracts;
using Ams.Membership.Domain;

namespace Ams.Membership.Tests;

public class ProfileValidationTests
{
    private const string ValidDni = "12345678Z";

    [Fact]
    public void Nif_is_optional_normalised_and_checked()
    {
        var errors = new Dictionary<string, string[]>();
        Assert.Null(ProfileValidation.Nif("  ", "nif", "r", "i", errors, required: false));
        Assert.Equal(ValidDni, ProfileValidation.Nif(" 12345678-z ", "nif", "r", "i", errors, required: false));
        Assert.Empty(errors);

        Assert.Null(ProfileValidation.Nif("12345678A", "nif", "r", "nif_invalid", errors, required: false));
        Assert.Equal(["nif_invalid"], errors["nif"]);
    }

    [Theory]
    [InlineData("+34 600 123 456", true)]
    [InlineData("600123456", true)]
    [InlineData("(91) 123-45-67", true)]
    [InlineData("12345", false)]
    [InlineData("abc123456", false)]
    [InlineData("+34 600 123 456 789 012 345", false)]
    public void Phone_shape(string phone, bool valid)
    {
        var errors = new Dictionary<string, string[]>();
        var result = ProfileValidation.Phone(phone, errors);
        Assert.Equal(valid, errors.Count == 0);
        Assert.Equal(valid, result is not null);
    }

    [Fact]
    public void Valid_guardian_is_normalised()
    {
        var guardian = ProfileValidation.Guardian(new GuardianData("  Marta Pérez López ", " 12345678-z", " Marta@Example.TEST ", null), out var errors);
        Assert.Empty(errors);
        Assert.Equal(new GuardianData("Marta Pérez López", ValidDni, "marta@example.test", null), guardian);
    }

    [Fact]
    public void Guardian_errors_are_reported_per_field()
    {
        var guardian = ProfileValidation.Guardian(new GuardianData("Marta", "bad", "nope", "12"), out var errors);
        Assert.Null(guardian);
        Assert.Equal(["guardian_name_incomplete"], errors["fullName"]);
        Assert.Equal(["guardian_nif_invalid"], errors["nif"]);
        Assert.Equal(["guardian_email_invalid"], errors["email"]);
        Assert.Equal(["guardian_phone_invalid"], errors["phone"]);
    }

    [Fact]
    public void Guardian_name_nif_and_email_are_required()
    {
        _ = ProfileValidation.Guardian(new GuardianData(string.Empty, null, string.Empty, null), out var errors);
        Assert.Equal(["guardian_name_required"], errors["fullName"]);
        Assert.Equal(["guardian_nif_required"], errors["nif"]);
        Assert.Equal(["guardian_email_required"], errors["email"]);
        Assert.False(errors.ContainsKey("phone"));
    }
}
