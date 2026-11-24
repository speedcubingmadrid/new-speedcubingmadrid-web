using Ams.Identity.Admin;
using Ams.Identity.Auth;

namespace Ams.Identity.Tests;

/// <summary>Validation and mail model of the board-side account security actions (the behaviour is covered by the integration tests).</summary>
public class AccountSecurityTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("  ab  ", false)]
    [InlineData("abc", true)]
    [InlineData("  Verificada por teléfono  ", true)]
    public void Reason_needs_three_to_200_characters_after_trimming(string? reason, bool valid) =>
        Assert.Equal(valid, new SecurityActionValidator().Validate(new SecurityActionBody(reason)).IsValid);

    [Fact]
    public void Reason_is_limited_to_200_characters()
    {
        Assert.True(new SecurityActionValidator().Validate(new SecurityActionBody(new string('x', 200))).IsValid);
        Assert.False(new SecurityActionValidator().Validate(new SecurityActionBody(new string('x', 201))).IsValid);
    }

    [Fact]
    public void Two_factor_reset_needs_reason_and_typed_username()
    {
        var validator = new ResetTwoFactorValidator();
        Assert.True(validator.Validate(new ResetTwoFactorBody("motivo válido", "ana.garcia")).IsValid);
        Assert.False(validator.Validate(new ResetTwoFactorBody("motivo válido", null)).IsValid);
        Assert.False(validator.Validate(new ResetTwoFactorBody("motivo válido", "  ")).IsValid);
        Assert.False(validator.Validate(new ResetTwoFactorBody(null, "ana.garcia")).IsValid);
        Assert.False(validator.Validate(new ResetTwoFactorBody("ab", "ana.garcia")).IsValid);
    }

    [Fact]
    public void Two_factor_reset_mail_uses_its_template_and_carries_only_the_name_and_the_close_sessions_link()
    {
        var mail = IdentityEmails.TwoFactorReset("ana@example.test", "  Ana ", "https://localhost/cerrar-sesiones?token=t", Guid.NewGuid());

        Assert.Equal("identity/two-factor-reset", mail.Template);
        Assert.Equal(["ana@example.test"], mail.To);
        Assert.Equal("security", mail.Category);
        Assert.Equal("Ana", mail.Model["name"]);
        Assert.Equal(["name", "close_sessions_link"], mail.Model.Keys.ToArray());
    }
}
