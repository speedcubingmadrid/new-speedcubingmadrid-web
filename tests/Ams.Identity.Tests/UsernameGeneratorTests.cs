using Ams.Identity.Domain;

namespace Ams.Identity.Tests;

public class UsernameGeneratorTests
{
    [Theory]
    [InlineData("Pablo", "Pérez", "pablo.perez")]
    [InlineData("María José", "García-López", "maria.garcia")]
    [InlineData("Íñigo", "Muñoz", "inigo.munoz")]
    [InlineData("Núria", "Ça Va", "nuria.ca")]
    [InlineData("Ñandú", "Ñoño", "nandu.nono")]
    [InlineData("  ana  ", "  DE LA  Cruz ", "ana.de")]
    [InlineData("Conor", "O'Brien", "conor.obrien")]
    [InlineData("Conor", "O’Brien", "conor.obrien")]
    [InlineData("Jean-Pierre", "Dupont", "jean.dupont")]
    [InlineData("-Ana", "--Ruiz", "ana.ruiz")]
    [InlineData("Ana", "Ruiz 2", "ana.ruiz")]
    public void BuildBase_normalises_names(string first, string last, string expected) =>
        Assert.Equal(expected, UsernameGenerator.BuildBase(first, last));

    [Theory]
    [InlineData("Li", "Wu", "li.wu")]
    [InlineData("X", "", "x00")]
    [InlineData("", "Y", "y00")]
    [InlineData("A", "B", "a.b")]
    [InlineData("", "", "user")]
    [InlineData(null, null, "user")]
    [InlineData("   ", "'''", "user")]
    [InlineData("'", "Pérez", "perez")]
    [InlineData("李", "王", "user")]
    public void BuildBase_handles_short_and_empty_input(string? first, string? last, string expected) =>
        Assert.Equal(expected, UsernameGenerator.BuildBase(first, last));

    [Fact]
    public void BuildBase_truncates_to_30_and_drops_dangling_dot()
    {
        // 29 + "." + "bcd" = 33 chars; cut at 30 leaves a trailing dot that is removed
        Assert.Equal(new string('a', 29), UsernameGenerator.BuildBase(new string('a', 29), "bcd"));
        // cut lands inside the last name
        Assert.Equal(new string('a', 28) + ".b", UsernameGenerator.BuildBase(new string('a', 28), "bcd"));
        Assert.Equal(new string('a', 30), UsernameGenerator.BuildBase(new string('a', 40), "bcd"));
    }
    [Theory]
    [InlineData("Pablo", "Pérez")]
    [InlineData("María José", "García-López")]
    [InlineData("X", "")]
    [InlineData("", "")]
    [InlineData("李", "王")]
    [InlineData("Ñ", "Ç")]
    public void BuildBase_always_satisfies_the_username_format(string first, string last)
    {
        var u = UsernameGenerator.BuildBase(first, last);
        Assert.Matches("^[a-z0-9._]{3,30}$", u);
        Assert.DoesNotContain("..", u, StringComparison.Ordinal);
        Assert.False(u.StartsWith('.') || u.EndsWith('.'));
    }

    [Fact]
    public async Task GenerateAsync_returns_base_when_free()
    {
        var name = await UsernameGenerator.GenerateAsync("Pablo", "Pérez", (_, _) => Task.FromResult(false), CancellationToken.None);
        Assert.Equal("pablo.perez", name);
    }

    [Fact]
    public async Task GenerateAsync_adds_numeric_suffix_on_collision()
    {
        HashSet<string> taken = ["pablo.perez", "pablo.perez2", "pablo.perez3"];
        var name = await UsernameGenerator.GenerateAsync("Pablo", "Pérez", (u, _) => Task.FromResult(taken.Contains(u)), CancellationToken.None);
        Assert.Equal("pablo.perez4", name);
    }

    [Fact]
    public async Task GenerateAsync_starts_suffixes_at_2()
    {
        var name = await UsernameGenerator.GenerateAsync("Pablo", "Pérez", (u, _) => Task.FromResult(u == "pablo.perez"), CancellationToken.None);
        Assert.Equal("pablo.perez2", name);
    }

    [Fact]
    public async Task GenerateAsync_keeps_suffixed_name_within_30_chars()
    {
        var baseName = UsernameGenerator.BuildBase(new string('a', 30), "b");
        Assert.Equal(30, baseName.Length);

        var name = await UsernameGenerator.GenerateAsync(new string('a', 30), "b", (u, _) => Task.FromResult(u == baseName), CancellationToken.None);
        Assert.Equal(30, name.Length);
        Assert.EndsWith("2", name, StringComparison.Ordinal);
        Assert.Matches("^[a-z0-9._]{3,30}$", name);
    }

    [Fact]
    public async Task GenerateAsync_passes_the_cancellation_token()
    {
        using var cts = new CancellationTokenSource();
        CancellationToken seen = default;
        await UsernameGenerator.GenerateAsync("A", "B", (_, ct) => { seen = ct; return Task.FromResult(false); }, cts.Token);
        Assert.Equal(cts.Token, seen);
    }
}


