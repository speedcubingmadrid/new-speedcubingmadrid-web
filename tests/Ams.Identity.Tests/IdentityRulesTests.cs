using Ams.Identity.Domain;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Identity.Tests;

public class IdentityRulesTests
{
    private static FakeTimeProvider Clock(string utc)
    {
        var clock = new FakeTimeProvider();
        clock.SetUtcNow(DateTimeOffset.Parse(utc, System.Globalization.CultureInfo.InvariantCulture));
        return clock;
    }

    [Theory]
    [InlineData("Ana")]
    [InlineData("María José")]
    [InlineData("García-López")]
    [InlineData("O'Brien")]
    [InlineData("O’Brien")]
    [InlineData("Ñandú")]
    [InlineData("Çelik")]
    [InlineData("李")]
    [InlineData("  Ana  ")]
    [InlineData("A")]
    public void Name_valid(string name) => Assert.True(new PersonNameValidator().Validate(name).IsValid);

    [Theory]
    [InlineData("", "name_required")]
    [InlineData("   ", "name_required")]
    [InlineData("Ana2", "name_invalid")]
    [InlineData("Ana_", "name_invalid")]
    [InlineData("-Ana", "name_invalid")]
    [InlineData("Ana@", "name_invalid")]
    [InlineData("Ana.", "name_invalid")]
    [InlineData("<script>", "name_invalid")]
    public void Name_invalid(string name, string code)
    {
        var result = new PersonNameValidator().Validate(name);
        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, e => e.ErrorCode == code);
    }

    [Fact]
    public void Name_length_limit_is_60()
    {
        Assert.True(new PersonNameValidator().Validate(new string('a', 60)).IsValid);
        var result = new PersonNameValidator().Validate(new string('a', 61));
        Assert.Contains(result.Errors, e => e.ErrorCode == "name_too_long");
    }

    [Fact]
    public void BirthDate_range()
    {
        var v = new BirthDateValidator(Clock("2026-11-15T12:00:00Z"));
        Assert.True(v.Validate(new DateOnly(1900, 1, 1)).IsValid);
        Assert.True(v.Validate(new DateOnly(2026, 11, 15)).IsValid);
        Assert.False(v.Validate(new DateOnly(1899, 12, 31)).IsValid);
        Assert.Contains(v.Validate(new DateOnly(2026, 11, 16)).Errors, e => e.ErrorCode == "birth_date_future");
        Assert.Contains(v.Validate(new DateOnly(1899, 12, 31)).Errors, e => e.ErrorCode == "birth_date_too_old");
    }

    [Fact]
    public void BirthDate_today_uses_madrid_date()
    {
        // 23:30 UTC on the 15th is already the 16th in Madrid
        var v = new BirthDateValidator(Clock("2026-11-15T23:30:00Z"));
        Assert.True(v.Validate(new DateOnly(2026, 11, 16)).IsValid);
        Assert.False(v.Validate(new DateOnly(2026, 11, 17)).IsValid);
    }

    [Theory]
    [InlineData("a@b.es")]
    [InlineData("Ana.Garcia@Example.COM")]
    [InlineData("  ana+tag@mail.example.org  ")]
    [InlineData("ñ@example.es")]
    public void Email_valid(string email) => Assert.True(new ContactEmailValidator().Validate(email).IsValid);

    [Theory]
    [InlineData("", "email_required")]
    [InlineData("   ", "email_required")]
    [InlineData("plain", "email_invalid")]
    [InlineData("a@b", "email_invalid")]
    [InlineData("@b.es", "email_invalid")]
    [InlineData("a@@b.es", "email_invalid")]
    [InlineData("a b@c.es", "email_invalid")]
    [InlineData("a@b..es", "email_invalid")]
    [InlineData("a@.es", "email_invalid")]
    public void Email_invalid(string email, string code) =>
        Assert.Contains(new ContactEmailValidator().Validate(email).Errors, e => e.ErrorCode == code);

    [Fact]
    public void Email_length_limit_is_254()
    {
        var ok = new string('a', 64) + "@" + new string('b', 63) + "." + new string('c', 63) + "." + new string('d', 58) + ".es"; // 254
        Assert.Equal(254, ok.Length);
        Assert.True(new ContactEmailValidator().Validate(ok).IsValid);
        Assert.Contains(new ContactEmailValidator().Validate(ok + "x").Errors, e => e.ErrorCode == "email_too_long");
    }

    [Theory]
    [InlineData("  Ana.Garcia@Example.COM ", "ana.garcia@example.com")]
    [InlineData("A@B.ES", "a@b.es")]
    [InlineData(null, "")]
    public void Email_normalisation(string? input, string expected) =>
        Assert.Equal(expected, IdentityRules.NormalizeEmail(input));

    [Theory]
    [InlineData(11, false)]
    [InlineData(12, true)]
    [InlineData(128, true)]
    [InlineData(129, false)]
    public void Password_length_bounds(int length, bool valid) =>
        Assert.Equal(valid, new PasswordValidator().Validate(new string('x', length)).IsValid);

    [Fact]
    public void Password_has_no_composition_rules()
    {
        Assert.True(new PasswordValidator().Validate("aaaaaaaaaaaa").IsValid);
        Assert.True(new PasswordValidator().Validate("            ").IsValid);
        Assert.True(new PasswordValidator().Validate("correct horse battery staple").IsValid);
        Assert.Contains(new PasswordValidator().Validate("").Errors, e => e.ErrorCode == "password_required");
        Assert.Contains(new PasswordValidator().Validate("short").Errors, e => e.ErrorCode == "password_too_short");
    }
}

