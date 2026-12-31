using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Competitions.Infrastructure;
using Ams.Identity.Contracts;
using Ams.Identity.Infrastructure;
using Ams.League.Application;
using Ams.League.Domain;
using Ams.League.Infrastructure;
using Ams.Membership.Infrastructure;
using Ams.Wca;
using Ams.Wca.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ams.Api.IntegrationTests.League;

/// <summary>
/// League data layer (phase 2, PR 2) against a real PostgreSQL with <see cref="FakeWcaClient"/>: a whole season (start
/// proposal, competition, adjustment, close) and the start of the next one. Only WCA IDs known to the fake take part, so
/// accounts with a WCA ID left by other tests are ignored (the WCA "does not know" them).
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class LeagueSeasonTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private static readonly DateOnly Today = MadridTime.DateOf(Now);
    private readonly WebApplicationFactory<Program> _factory;
    private readonly FakeWcaClient _wca = new();

    public LeagueSeasonTests(ApiFixture fixture)
    {
        _factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveOutboxDispatcher();
            services.RemoveAll<IWcaClient>();
            services.AddSingleton<IWcaClient>(_wca);
        }));
    }

    public async Task InitializeAsync()
    {
        _ = _factory.Server;
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LeagueDbContext>();
        await db.Database.ExecuteSqlRawAsync(
            "TRUNCATE league.seasons, league.opt_outs, league.person_ranks CASCADE");
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static string Letters(int n = 4) =>
        new([.. Guid.NewGuid().ToString("N")[..n].Select(c => (char)(c is >= '0' and <= '9' ? 'A' + (c - '0') : char.ToUpperInvariant(c)))]);

    private async Task<T> InScope<T>(Func<IServiceProvider, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider);
    }

    /// <summary>A member with a WCA ID known to the fake WCA (rank <paramref name="rank"/> in 333 and 222).</summary>
    private async Task<(Guid Id, string WcaId)> MemberAsync(string name, int rank, DateTimeOffset? memberSince = null, bool member = true)
    {
        var wcaId = "2099" + Letters() + "01";
        var id = await InScope(async sp =>
        {
            var result = await sp.GetRequiredService<IIdentityApi>().RegisterAsync(
                new RegisterAccountRequest("Liga", name, AuthHost.NewEmail(), AuthHost.Password), signIn: false);
            var accountId = result.AccountId!.Value;
            await sp.GetRequiredService<IdentityDbContext>().Accounts.Where(a => a.Id == accountId)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.WcaId, wcaId));
            if (member)
            {
                var db = sp.GetRequiredService<MembershipDbContext>();
                var start = memberSince ?? Now.AddDays(-30);
                db.Periods.Add(new MembershipPeriod
                {
                    Id = Guid.CreateVersion7(),
                    AccountId = accountId,
                    StartsAt = start,
                    EndsAt = start.AddYears(1),
                    Cause = "join",
                    CreatedAt = start,
                });
                await db.SaveChangesAsync();
            }

            return accountId;
        });
        _wca.PersonRanks[wcaId] = new WcaPersonRanks($"Liga {name}", new Dictionary<string, WcaEventRanks>
        {
            ["333"] = new(rank, rank - 1),
            ["222"] = new(rank, rank - 1),
        });
        return (id, wcaId);
    }

    private static SeasonInput Input(string code, DateOnly start, DateOnly end, int n = 4, int x = 2) =>
        new(code, $"Temporada {code}", start, end, n, x, FamilyMaxPoints: 3, Events: ["333", "222"], FamilyEvents: ["333"]);

    private static WcaCompetition Competition(string id, DateOnly start) =>
        new(id, id, "Madrid", "ES", start, start.AddDays(1), Now.AddDays(-60), null, null, null, default);

    [Fact]
    public async Task A_whole_season_scores_closes_and_hands_its_divisions_to_the_next()
    {
        var p = new List<(Guid Id, string WcaId)>();
        for (var i = 1; i <= 8; i++)
        {
            p.Add(await MemberAsync("Persona" + (char)('A' + i), i * 100));
        }

        var late = await MemberAsync("Late", 50, memberSince: Now.AddDays(-2)); // best SOR AMS, joined after the competition
        var notMember = await MemberAsync("NoMember", 10, member: false);
        var optedOut = await MemberAsync("Opted", 20);
        await InScope(async sp =>
        {
            var db = sp.GetRequiredService<LeagueDbContext>();
            db.OptOuts.Add(new OptOut { AccountId = optedOut.Id, CreatedAt = Now });
            return await db.SaveChangesAsync();
        });

        // Season 1 with N = 4, X = 2.
        var code = "t-" + Letters().ToLowerInvariant();
        var seasonId = await InScope(async sp =>
            (await sp.GetRequiredService<SeasonSetupService>().CreateAsync(Input(code, Today.AddDays(-10), Today.AddDays(100)), default)).Value);
        var proposal = await InScope(sp => sp.GetRequiredService<SeasonSetupService>().ProposeStartAsync(seasonId, rebalance: false, default));
        Assert.True(proposal.IsSuccess);
        Assert.Equal(9, proposal.Value.Standard); // P1..P8 + Late; not the non-member nor the opted out
        Assert.Equal([4, 5], proposal.Value.DivisionSizes); // 9 = 4 + 5 (a last group of 1 < X joins division 2)
        Assert.False(proposal.Value.FamilyHeld);
        Assert.True((await InScope(sp => sp.GetRequiredService<SeasonSetupService>().ConfirmStartAsync(seasonId, default))).IsSuccess);

        var participants = await InScope(sp => sp.GetRequiredService<LeagueDbContext>().Participants.AsNoTracking()
            .Where(x => x.SeasonId == seasonId).ToDictionaryAsync(x => x.AccountId));
        Assert.DoesNotContain(notMember.Id, participants.Keys);
        Assert.DoesNotContain(optedOut.Id, participants.Keys);
        Assert.Equal(1, participants[late.Id].Division);
        Assert.Equal([1, 1, 1, 2, 2, 2, 2, 2], p.Select(x => participants[x.Id].Division));
        Assert.Equal("Liga PersonaB", participants[p[0].Id].Name);

        // A gold competition five days ago: P8 1st, P1 2nd, P2 3rd, P5 4th, Late 5th (not a member yet: not scored).
        var compId = "LigaTest" + Letters(6) + "2099";
        _wca.Add(Competition(compId, Today.AddDays(-5)));
        Assert.True((await InScope(sp => sp.GetRequiredService<SeasonSetupService>()
            .SetCompetitionAsync(seasonId, compId, CompetitionCategory.Gold, default))).IsSuccess);

        var early = await InScope(sp => sp.GetRequiredService<SeasonScoringService>().ProcessCompetitionAsync(seasonId, compId, false, default));
        Assert.Equal("results_not_published", early.Error.Code);

        string[] order = [p[7].WcaId, p[0].WcaId, p[1].WcaId, p[4].WcaId, late.WcaId];
        _wca.Results[compId] = [.. order.Select((w, i) => new WcaResult("333", "1", i + 1, w))];
        var processed = await InScope(sp => sp.GetRequiredService<SeasonScoringService>().ProcessCompetitionAsync(seasonId, compId, false, default));
        Assert.True(processed.IsSuccess);
        Assert.Equal(4, processed.Value.Scored);

        var results = await InScope(sp => sp.GetRequiredService<LeagueDbContext>().CompetitionResults.AsNoTracking()
            .Where(r => r.SeasonId == seasonId).ToDictionaryAsync(r => r.AccountId));
        Assert.Equal((1, 2, 6), (results[p[0].Id].Division, results[p[0].Id].Sor, results[p[0].Id].Points)); // first of division 1: X × 3
        Assert.Equal(3, results[p[1].Id].Points);
        Assert.Equal((2, 1, 6), (results[p[7].Id].Division, results[p[7].Id].OverallPosition, results[p[7].Id].Points));
        Assert.Equal(3, results[p[4].Id].Points);
        Assert.DoesNotContain(late.Id, results.Keys);

        // Processing again uses the stored snapshot; a refresh stores a new one.
        await InScope(sp => sp.GetRequiredService<SeasonScoringService>().ProcessCompetitionAsync(seasonId, compId, false, default));
        Assert.Equal(1, await SnapshotsAsync(compId));
        await InScope(sp => sp.GetRequiredService<SeasonScoringService>().ProcessCompetitionAsync(seasonId, compId, true, default));
        Assert.Equal(2, await SnapshotsAsync(compId));

        // A manual adjustment puts P3 between P1 and P2.
        Assert.True((await InScope(sp => sp.GetRequiredService<SeasonScoringService>()
            .AdjustAsync(seasonId, p[2].Id, 4, "Juez: penalización revisada", null, default))).IsSuccess);
        var standings = await StandingsAsync(seasonId);
        Assert.Equal([6, 4, 3, 0], new[] { p[0], p[2], p[1], late }.Select(x => standings[x.Id].Points));
        Assert.Equal(2, standings[p[2].Id].Rank);

        // Close: P8, P5 and P4 (tie at 0 with P6 and P7, best close SOR AMS) go up; Late, P2 and P3 go down.
        Assert.True((await InScope(sp => sp.GetRequiredService<SeasonScoringService>().ProposeCloseAsync(seasonId, default))).IsSuccess);
        Assert.True((await InScope(sp => sp.GetRequiredService<SeasonScoringService>().ConfirmCloseAsync(seasonId, default))).IsSuccess);
        standings = await StandingsAsync(seasonId);
        Assert.All(new[] { p[7], p[4], p[3] }, x => Assert.Equal(("up", 1), (standings[x.Id].Movement, standings[x.Id].NextDivision)));
        Assert.All(new[] { late, p[1], p[2] }, x => Assert.Equal(("down", 2), (standings[x.Id].Movement, standings[x.Id].NextDivision)));
        Assert.Equal("stay", standings[p[0].Id].Movement);

        // Season 2 keeps the resulting divisions, not the SOR AMS (Late has the best one and plays division 2).
        var next = await InScope(async sp =>
            (await sp.GetRequiredService<SeasonSetupService>().CreateAsync(Input(code + "-2", Today.AddDays(101), Today.AddDays(400)), default)).Value);
        Assert.True((await InScope(sp => sp.GetRequiredService<SeasonSetupService>().ProposeStartAsync(next, rebalance: false, default))).IsSuccess);
        var nextDivisions = await InScope(sp => sp.GetRequiredService<LeagueDbContext>().Participants.AsNoTracking()
            .Where(x => x.SeasonId == next).ToDictionaryAsync(x => x.AccountId, x => x.Division));
        Assert.Equal(2, nextDivisions[late.Id]);
        Assert.Equal([1, 2, 2, 1, 1, 2, 2, 1], p.Select(x => nextDivisions[x.Id]));

        // A board rebalance goes back to the SOR AMS order.
        Assert.True((await InScope(sp => sp.GetRequiredService<SeasonSetupService>().ProposeStartAsync(next, rebalance: true, default))).IsSuccess);
        nextDivisions = await InScope(sp => sp.GetRequiredService<LeagueDbContext>().Participants.AsNoTracking()
            .Where(x => x.SeasonId == next).ToDictionaryAsync(x => x.AccountId, x => x.Division));
        Assert.Equal(1, nextDivisions[late.Id]);
    }

    [Fact]
    public async Task Board_values_and_competitions_are_validated()
    {
        var setup = (Func<IServiceProvider, SeasonSetupService>)(sp => sp.GetRequiredService<SeasonSetupService>());
        var bad = await InScope(sp => setup(sp).CreateAsync(Input("t-bad", Today, Today.AddDays(10), n: 10, x: 4), default));
        Assert.Equal("max_points_out_of_range", bad.Error.Code);
        var badCode = await InScope(sp => setup(sp).CreateAsync(Input("Bad Code", Today, Today.AddDays(10)), default));
        Assert.Equal("season_code_invalid", badCode.Error.Code);

        var seasonId = await InScope(async sp => (await setup(sp).CreateAsync(Input("t-v" + Letters().ToLowerInvariant(), Today, Today.AddDays(30)), default)).Value);
        var outside = "LigaFuera" + Letters(6) + "2099";
        _wca.Add(Competition(outside, Today.AddDays(60)));
        Assert.Equal("competition_outside_season",
            (await InScope(sp => setup(sp).SetCompetitionAsync(seasonId, outside, CompetitionCategory.Bronze, default))).Error.Code);
        Assert.Equal("competition_not_found",
            (await InScope(sp => setup(sp).SetCompetitionAsync(seasonId, "NoExiste2099", CompetitionCategory.Bronze, default))).Error.Code);
        Assert.Equal("season_no_proposal", (await InScope(sp => setup(sp).ConfirmStartAsync(seasonId, default))).Error.Code);
        Assert.Equal("season_not_running",
            (await InScope(sp => sp.GetRequiredService<SeasonScoringService>().RecalculateStandingsAsync(seasonId, default))).Error.Code);
    }

    private Task<int> SnapshotsAsync(string competitionId) => InScope(sp =>
        sp.GetRequiredService<CompetitionsDbContext>().ResultsSnapshots.CountAsync(s => s.CompetitionId == competitionId));

    private Task<Dictionary<Guid, StandingRow>> StandingsAsync(Guid seasonId) => InScope(sp =>
        sp.GetRequiredService<LeagueDbContext>().Standings.AsNoTracking().Where(s => s.SeasonId == seasonId).ToDictionaryAsync(s => s.AccountId));
}
