using Ams.Identity.Domain;

namespace Ams.Identity.Tests;

public class NifValidatorTests
{
    [Theory]
    [InlineData("12345678Z")]
    [InlineData("00000000T")]
    [InlineData("99999999R")]
    [InlineData("00000023T")]
    [InlineData("00000001R")]
    [InlineData("00000022E")]
    public void Valid_dni(string nif)
    {
        Assert.True(NifValidator.TryNormalize(nif, out var normalized, out var kind));
        Assert.Equal(nif, normalized);
        Assert.Equal(NifKind.Dni, kind);
    }

    [Theory]
    [InlineData("X1234567L")]
    [InlineData("Y1234567X")]
    [InlineData("Z1234567R")]
    [InlineData("X0000000T")]
    public void Valid_nie(string nif)
    {
        Assert.True(NifValidator.TryNormalize(nif, out var normalized, out var kind));
        Assert.Equal(nif, normalized);
        Assert.Equal(NifKind.Nie, kind);
    }

    [Theory]
    [InlineData("12345678z", "12345678Z")]
    [InlineData(" 12345678Z ", "12345678Z")]
    [InlineData("12345678-Z", "12345678Z")]
    [InlineData("12345678 - z", "12345678Z")]
    [InlineData("x-1234567-l", "X1234567L")]
    [InlineData("\t y1234567x\n", "Y1234567X")]
    public void Accepts_lowercase_spaces_and_hyphen_and_normalises(string input, string expected)
    {
        Assert.True(NifValidator.TryNormalize(input, out var normalized, out _));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("12345678A")] // wrong letter
    [InlineData("X1234567A")] // wrong letter NIE
    [InlineData("Y1234567L")]
    [InlineData("12345678")] // no letter
    [InlineData("1234567Z")] // 7 digits
    [InlineData("123456789Z")] // 9 digits
    [InlineData("1234567ZZ")]
    [InlineData("A1234567L")] // bad prefix
    [InlineData("T1234567L")]
    [InlineData("X12345678")]
    [InlineData("XX234567L")]
    [InlineData("1234A678Z")]
    [InlineData("12345678Ñ")]
    [InlineData("١٢٣٤٥٦٧٨Z")] // non-ASCII digits
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(null)]
    public void Invalid(string? input)
    {
        Assert.False(NifValidator.IsValid(input));
        Assert.False(NifValidator.TryNormalize(input, out var normalized, out _));
        Assert.Equal(string.Empty, normalized);
    }

    [Fact]
    public void Control_letter_depends_on_mod_23_for_every_remainder()
    {
        const string letters = "TRWAGMYFPDXBNJZSQVHLCKE";
        for (var i = 0; i < 23; i++)
        {
            Assert.True(NifValidator.IsValid($"{i:D8}{letters[i]}"), $"remainder {i}");
            Assert.False(NifValidator.IsValid($"{i:D8}{letters[(i + 1) % 23]}"), $"remainder {i} wrong letter");
        }
    }
}
