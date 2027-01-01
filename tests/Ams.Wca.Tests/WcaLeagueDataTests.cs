using System.Net;
using Ams.Wca;
using static Ams.Wca.Tests.TestSupport;

namespace Ams.Wca.Tests;

public class WcaLeagueDataTests
{
    [Fact]
    public async Task Results_keep_event_round_position_and_wca_id()
    {
        var handler = new StubHandler((_, _) => Json("""
            [
              {"id":1,"name":"Ana","country_iso2":"ES","competition_id":"MadridOpen2027","pos":1,"best":700,"average":800,
               "event_id":"333","round_type_id":"f","format_id":"a","wca_id":"2015anaa01","attempts":[1,2,3,4,5]},
              {"id":2,"name":"Bea","pos":2,"event_id":"333","round_type_id":"f","wca_id":"2016BEAA01"},
              {"id":3,"name":"No id","pos":3,"event_id":"333","round_type_id":"f","wca_id":null}
            ]
            """));
        var (client, provider) = Build(handler);
        await using var sp = provider;

        var results = await client.GetCompetitionResultsAsync("MadridOpen2027", CancellationToken.None);

        Assert.Equal([new WcaResult("333", "f", 1, "2015ANAA01"), new WcaResult("333", "f", 2, "2016BEAA01")], results);
        Assert.EndsWith("/api/v0/competitions/MadridOpen2027/results", handler.Requests[0].Uri.AbsolutePath);
    }

    [Fact]
    public async Task Results_not_published_are_empty()
    {
        var handler = new StubHandler((_, n) => n == 1 ? Json("[]") : new HttpResponseMessage(HttpStatusCode.NotFound));
        var (client, provider) = Build(handler);
        await using var sp = provider;

        Assert.Empty(await client.GetCompetitionResultsAsync("A2027", CancellationToken.None));
        Assert.Empty(await client.GetCompetitionResultsAsync("B2027", CancellationToken.None));
    }

    [Fact]
    public async Task Person_ranks_are_the_world_ranks_per_event()
    {
        var handler = new StubHandler((_, _) => Json("""
            {"person":{"wca_id":"2015ANAA01","name":"Ana"},"competition_count":3,
             "personal_records":{
               "333":{"single":{"best":700,"world_rank":1500,"continental_rank":400,"national_rank":50},
                      "average":{"best":800,"world_rank":2000,"continental_rank":500,"national_rank":60}},
               "333bf":{"single":{"best":60000,"world_rank":9000}}
             }}
            """));
        var (client, provider) = Build(handler);
        await using var sp = provider;

        var ranks = await client.GetPersonRanksAsync("2015ana a01".Replace(" ", "", StringComparison.Ordinal), CancellationToken.None);

        Assert.NotNull(ranks);
        Assert.Equal("Ana", ranks.Name);
        Assert.Equal(new WcaEventRanks(2000, 1500), ranks.Ranks["333"]);
        Assert.Equal(new WcaEventRanks(null, 9000), ranks.Ranks["333bf"]);
        Assert.Equal(3, ranks.CompetitionCount);
        Assert.Equal(new WcaEventRecord(700, 1500, 50, 800, 2000, 60), ranks.Records!["333"]);
        Assert.Equal(new WcaEventRecord(60000, 9000, null, null, null, null), ranks.Records["333bf"]);
        Assert.EndsWith("/api/v0/persons/2015ANAA01", handler.Requests[0].Uri.AbsolutePath);
    }

    [Fact]
    public async Task Unknown_person_is_null_and_a_person_without_records_is_empty()
    {
        var handler = new StubHandler((_, n) => n == 1
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : Json("""{"person":{"wca_id":"2026NEWW01"},"personal_records":{}}"""));
        var (client, provider) = Build(handler);
        await using var sp = provider;

        Assert.Null(await client.GetPersonRanksAsync("2026NEWW01", CancellationToken.None));
        Assert.Empty((await client.GetPersonRanksAsync("2026NEWW01", CancellationToken.None))!.Ranks);
    }

    [Fact]
    public void Round_types_order_from_qualification_to_final()
    {
        string[] types = ["f", "1", "c", "2", "d", "3", "0"];

        Assert.Equal(["0", "d", "1", "2", "3", "c", "f"], types.OrderBy(WcaRoundTypes.Order));
    }
}
