using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Ams.Wca;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using static Ams.Wca.Tests.TestSupport;

namespace Ams.Wca.Tests;

public class WcaClientTests
{
    private static readonly DateOnly Today = new(2026, 11, 15);

    private static string Page(params string[] comps) => "[" + string.Join(",", comps) + "]";

    [Fact]
    public async Task Paginates_until_an_empty_page_and_does_not_assume_order()
    {
        var handler = new StubHandler((req, _) =>
        {
            var page = System.Web.HttpUtility.ParseQueryString(req.RequestUri!.Query)["page"];
            return Json(page switch
            {
                "1" => Page(Comp("Zeta", start: "2027-05-01"), Comp("Alpha", start: "2027-01-01")),
                "2" => Page(Comp("Mid", start: "2027-03-01")),
                "3" => Page(Comp("Beta", start: "2027-02-01")),
                _ => "[]",
            });
        });
        var (client, provider) = Build(handler);
        await using var sp = provider;

        var result = await client.GetUpcomingCompetitionsAsync("ES", Today, CancellationToken.None);

        Assert.Equal(["Zeta", "Alpha", "Mid", "Beta"], result.Select(c => c.Id));
        Assert.Equal(4, handler.Calls); // pages 1, 2, 3 and the empty 4
        Assert.Contains("country_iso2=ES", handler.Requests[0].Uri.Query);
        Assert.Contains("start=2026-11-15", handler.Requests[0].Uri.Query);
        Assert.Contains("page=4", handler.Requests[3].Uri.Query);
        Assert.Equal("AMS-Web (contacto@speedcubingmadrid.org)", handler.Requests[0].UserAgent);
        Assert.StartsWith("https://www.worldcubeassociation.org/api/v0/competitions", handler.Requests[0].Uri.ToString());
    }

    [Fact]
    public async Task Duplicates_across_pages_are_collapsed()
    {
        var handler = new StubHandler((req, n) => Json(n switch
        {
            1 => Page(Comp("A"), Comp("B")),
            2 => Page(Comp("B"), Comp("C")),
            _ => "[]",
        }));
        var (client, provider) = Build(handler);
        await using var sp = provider;

        var result = await client.GetUpcomingCompetitionsAsync("ES", Today, CancellationToken.None);

        Assert.Equal(["A", "B", "C"], result.Select(c => c.Id));
    }

    [Fact]
    public async Task Cancelled_are_skipped_by_default_and_returned_on_request()
    {
        var handler = new StubHandler((req, n) => Json(n == 1
            ? Page(Comp("Ok"), Comp("Gone", cancelledAt: "2026-11-01T00:00:00.000Z"))
            : "[]"));
        var (client, provider) = Build(handler);
        await using var sp = provider;

        var skipped = await client.GetUpcomingCompetitionsAsync("ES", Today, CancellationToken.None);
        Assert.Equal(["Ok"], skipped.Select(c => c.Id));

        var handler2 = new StubHandler((req, n) => Json(n == 1
            ? Page(Comp("Ok"), Comp("Gone", cancelledAt: "2026-11-01T00:00:00.000Z"))
            : "[]"));
        var (client2, provider2) = Build(handler2);
        await using var sp2 = provider2;
        var all = await client2.GetUpcomingCompetitionsAsync("ES", Today, includeCancelled: true, CancellationToken.None);
        Assert.Equal(["Ok", "Gone"], all.Select(c => c.Id));
        Assert.True(all[1].IsCancelled);
        Assert.False(all[0].IsCancelled);
    }

    [Fact]
    public async Task Retries_on_503_then_succeeds()
    {
        var handler = new StubHandler((req, n) => n < 3
            ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
            : Json("[]"));
        var (client, provider) = Build(handler);
        await using var sp = provider;

        var result = await client.GetUpcomingCompetitionsAsync("ES", Today, CancellationToken.None);

        Assert.Empty(result);
        Assert.Equal(3, handler.Calls);
    }

    [Fact]
    public async Task Gives_up_after_the_configured_retries_and_throws()
    {
        var handler = new StubHandler((req, n) => new HttpResponseMessage(HttpStatusCode.BadGateway));
        var (client, provider) = Build(handler);
        await using var sp = provider;

        await Assert.ThrowsAsync<HttpRequestException>(
            () => client.GetUpcomingCompetitionsAsync("ES", Today, CancellationToken.None));
        Assert.Equal(3, handler.Calls); // 1 attempt + 2 retries (2 s and 5 s in production)
    }

    [Fact]
    public async Task Does_not_retry_on_404_and_returns_null_for_a_missing_competition()
    {
        var handler = new StubHandler((req, n) => new HttpResponseMessage(HttpStatusCode.NotFound));
        var (client, provider) = Build(handler);
        await using var sp = provider;

        Assert.Null(await client.GetCompetitionAsync("Nope2027", CancellationToken.None));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Retry_After_on_429_is_honoured()
    {
        var handler = new StubHandler((req, n) =>
        {
            if (n > 1)
            {
                return Json("[]");
            }

            var r = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            r.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
            return r;
        });
        var (client, provider) = Build(handler);
        await using var sp = provider;

        var sw = Stopwatch.StartNew();
        await client.GetUpcomingCompetitionsAsync("ES", Today, CancellationToken.None);
        sw.Stop();

        Assert.Equal(2, handler.Calls);
        Assert.True(sw.Elapsed >= TimeSpan.FromMilliseconds(900), $"waited only {sw.Elapsed}");
    }

    [Fact]
    public async Task Requests_are_spaced_by_the_shared_rate_limiter()
    {
        var handler = new StubHandler((req, n) => n < 4 ? Json(Page(Comp("C" + n))) : Json("[]"));
        var (client, provider) = Build(handler, new() { ["Wca:MinRequestInterval"] = "00:00:00.200" });
        await using var sp = provider;

        await client.GetUpcomingCompetitionsAsync("ES", Today, CancellationToken.None);

        Assert.Equal(4, handler.Calls);
        var span = handler.Requests[3].At - handler.Requests[0].At;
        Assert.True(span >= TimeSpan.FromMilliseconds(500), $"4 requests took only {span}"); // 3 gaps of 200 ms, with tolerance
    }

    [Fact]
    public async Task Configuration_overrides_base_url_and_user_agent()
    {
        var handler = new StubHandler((req, n) => Json("[]"));
        var (client, provider) = Build(handler, new()
        {
            ["Wca:BaseUrl"] = "https://wca.test/api/v0",
            ["Wca:UserAgent"] = "Test-Agent (x@y.z)",
        });
        await using var sp = provider;

        await client.GetUpcomingCompetitionsAsync("ES", Today, CancellationToken.None);

        Assert.StartsWith("https://wca.test/api/v0/competitions?", handler.Requests[0].Uri.ToString());
        Assert.Equal("Test-Agent (x@y.z)", handler.Requests[0].UserAgent);
    }

    [Fact]
    public async Task Real_page_fixture_deserialises_and_drops_personal_data_from_raw()
    {
        var handler = new StubHandler((req, n) => Json(n == 1 ? Fixture("competitions-es-page1.json") : "[]"));
        var (client, provider) = Build(handler);
        await using var sp = provider;

        var result = await client.GetUpcomingCompetitionsAsync("ES", Today, CancellationToken.None);

        Assert.Equal(9, result.Count);
        var ecija = result.Single(c => c.Id == "EcijaOpen2027");
        Assert.Equal("Écija, Sevilla", ecija.City);
        Assert.Equal("ES", ecija.CountryIso2);
        Assert.Equal(new DateOnly(2027, 1, 30), ecija.StartDate);
        Assert.Equal(new DateOnly(2027, 1, 31), ecija.EndDate);
        Assert.Equal(DateTimeOffset.Parse("2026-10-22T11:40:52Z", System.Globalization.CultureInfo.InvariantCulture), ecija.AnnouncedAt);
        Assert.Null(ecija.CancelledAt);
        Assert.Equal("Casino de Artesanos", ecija.Venue);
        Assert.Equal("https://www.worldcubeassociation.org/competitions/EcijaOpen2027", ecija.Url);
        Assert.Equal("EcijaOpen2027", ecija.Raw.GetProperty("id").GetString());
        Assert.False(ecija.Raw.TryGetProperty("delegates", out _));
    }

    [Fact]
    public async Task Raw_never_keeps_delegates_or_organizers()
    {
        var handler = new StubHandler((req, n) => Json(n == 1 ? Page(Comp("A")) : "[]"));
        var (client, provider) = Build(handler);
        await using var sp = provider;

        var c = Assert.Single(await client.GetUpcomingCompetitionsAsync("ES", Today, CancellationToken.None));

        Assert.False(c.Raw.TryGetProperty("delegates", out _));
        Assert.False(c.Raw.TryGetProperty("organizers", out _));
        Assert.Equal("A name", c.Raw.GetProperty("name").GetString());
    }

    [Fact]
    public async Task Single_competition_fixture_deserialises()
    {
        var handler = new StubHandler((req, n) => Json(Fixture("competition-MadridChessOpen2026.json")));
        var (client, provider) = Build(handler);
        await using var sp = provider;

        var c = await client.GetCompetitionAsync("MadridChessOpen2026", CancellationToken.None);

        Assert.NotNull(c);
        Assert.Equal("Madrid", c.City);
        Assert.Equal("Move & Clock Madrid Chess Open 2026", c.Name);
        Assert.Equal("[Ajedrez con Cabeza](https://ajedrezconcabeza.com/)", c.Venue);
        Assert.EndsWith("/competitions/MadridChessOpen2026", handler.Requests[0].Uri.AbsolutePath);
    }

    [Fact]
    public void Invalid_base_url_fails_on_resolution()
    {
        var handler = new StubHandler((req, n) => Json("[]"));
        var (_, provider) = Build(handler);
        provider.Dispose();

        var cfg = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Wca:BaseUrl"] = "not a url" }).Build();
        var services = new ServiceCollection().AddLogging();
        services.AddWcaClient(cfg);
        using var p = services.BuildServiceProvider();
        Assert.Throws<Microsoft.Extensions.Options.OptionsValidationException>(
            () => p.GetRequiredService<Microsoft.Extensions.Options.IOptions<WcaOptions>>().Value);
    }
}
