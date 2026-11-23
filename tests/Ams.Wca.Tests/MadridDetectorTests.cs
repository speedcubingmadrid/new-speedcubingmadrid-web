using Ams.Wca;
using Ams.Wca.Testing;
using Microsoft.Extensions.Time.Testing;
using System.Net.Http.Headers;

namespace Ams.Wca.Tests;

public class MadridDetectorTests
{
    private readonly MadridDetector _detector = new();

    [Theory]
    [InlineData("Madrid", true)]
    [InlineData("MADRID", true)]
    [InlineData("madrid", true)]
    [InlineData("El Vellón, Madrid", true)]
    [InlineData("Alcalá de Henares, Madrid", true)]
    [InlineData("Móstoles, Comunidad de Madrid", true)]
    [InlineData("Madrid, Madrid", true)]
    [InlineData("Madridejos, Toledo", false)]
    [InlineData("Barakaldo, Bizkaia", false)]
    [InlineData("Écija, Sevilla", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Default_keyword_matches_whole_word_ignoring_case_and_accents(string? city, bool expected) =>
        Assert.Equal(expected, _detector.IsMadrid(city));

    [Fact]
    public void Custom_keywords_are_diacritic_insensitive_and_replace_the_default()
    {
        var d = new MadridDetector(["Alcalá de Henares", "Getafe"]);

        Assert.True(d.IsMadrid("Alcala de Henares"));
        Assert.True(d.IsMadrid("GETAFE, Madrid"));
        Assert.False(d.IsMadrid("Madrid"));
    }

    [Fact]
    public void Empty_keyword_list_falls_back_to_madrid() =>
        Assert.True(new MadridDetector([" ", ""]).IsMadrid("Madrid"));

    [Fact]
    public void Competition_overload_uses_the_city()
    {
        var c = new FakeWcaClient();
        var comp = new WcaCompetition("X", "X", "Madrid", "ES", new(2027, 1, 1), new(2027, 1, 1), null, null, null, null,
            System.Text.Json.JsonDocument.Parse("{}").RootElement);
        c.Add(comp);
        Assert.True(_detector.IsMadrid(comp));
    }
}

public class WcaRetryDelayTests
{
    private readonly WcaOptions _o = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 15, 12, 0, 0, TimeSpan.Zero));

    [Theory]
    [InlineData(0, 2)]
    [InlineData(1, 5)]
    [InlineData(2, 5)]
    public void Default_delays_are_2s_then_5s(int attempt, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), WcaRetryDelay.Compute(_o, attempt, null, _time.GetUtcNow()));

    [Fact]
    public void Retry_After_delta_replaces_the_default() =>
        Assert.Equal(TimeSpan.FromSeconds(7),
            WcaRetryDelay.Compute(_o, 0, new RetryConditionHeaderValue(TimeSpan.FromSeconds(7)), _time.GetUtcNow()));

    [Fact]
    public void Retry_After_is_capped_at_10_seconds() =>
        Assert.Equal(TimeSpan.FromSeconds(10),
            WcaRetryDelay.Compute(_o, 0, new RetryConditionHeaderValue(TimeSpan.FromMinutes(5)), _time.GetUtcNow()));

    [Fact]
    public void Retry_After_http_date_is_relative_to_now()
    {
        var header = new RetryConditionHeaderValue(_time.GetUtcNow().AddSeconds(4));
        Assert.Equal(TimeSpan.FromSeconds(4), WcaRetryDelay.Compute(_o, 0, header, _time.GetUtcNow()));
        _time.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.Zero, WcaRetryDelay.Compute(_o, 0, header, _time.GetUtcNow()));
    }
}

public class FakeWcaClientTests
{
    private static WcaCompetition C(string id, string start, string? cancelled = null) =>
        new(id, id, "Madrid", "ES", DateOnly.Parse(start, System.Globalization.CultureInfo.InvariantCulture), DateOnly.Parse(start, System.Globalization.CultureInfo.InvariantCulture), null,
            cancelled is null ? null : DateTimeOffset.Parse(cancelled, System.Globalization.CultureInfo.InvariantCulture), null, null,
            System.Text.Json.JsonDocument.Parse("{}").RootElement);

    [Fact]
    public async Task Filters_by_country_start_and_cancelled()
    {
        var fake = new FakeWcaClient().Add(C("Past", "2026-01-01"), C("Future", "2027-01-01"), C("Gone", "2027-02-01", "2026-11-01"));

        var def = await fake.GetUpcomingCompetitionsAsync("es", new DateOnly(2026, 11, 15), CancellationToken.None);
        var all = await fake.GetUpcomingCompetitionsAsync("ES", new DateOnly(2026, 11, 15), true, CancellationToken.None);

        Assert.Equal(["Future"], def.Select(c => c.Id));
        Assert.Equal(["Future", "Gone"], all.Select(c => c.Id));
        Assert.Null(await fake.GetCompetitionAsync("Nope", CancellationToken.None));
        Assert.NotNull(await fake.GetCompetitionAsync("Gone", CancellationToken.None));
    }

    [Fact]
    public async Task FailWith_simulates_an_outage()
    {
        var fake = new FakeWcaClient { FailWith = new HttpRequestException("down") };
        await Assert.ThrowsAsync<HttpRequestException>(
            () => fake.GetUpcomingCompetitionsAsync("ES", new DateOnly(2026, 11, 15), CancellationToken.None));
    }
}
