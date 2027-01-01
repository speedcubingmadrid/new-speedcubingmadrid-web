using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Api.IntegrationTests.Membership;
using Ams.Competitions.Contracts;
using Ams.Competitions.Infrastructure;
using Ams.Identity.Contracts;
using Ams.Identity.Infrastructure;
using Ams.League.Application;
using Ams.League.Contracts;
using Ams.League.Domain;
using Ams.League.Infrastructure;
using Ams.Membership.Infrastructure;
using Ams.Wca;
using Ams.Wca.Testing;
using System.Net;
using System.Text.Json;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Hosting;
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
    private readonly CapturingEmailTransport _mail = new();

    public LeagueSeasonTests(ApiFixture fixture)
    {
        _factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveOutboxDispatcher();
            services.RemoveAll<IWcaClient>();
            services.AddSingleton<IWcaClient>(_wca);
            services.RemoveAll<Ams.Messaging.Contracts.IEmailTransport>();
            services.AddSingleton<Ams.Messaging.Contracts.IEmailTransport>(_mail);
            services.AddTransient<IStartupFilter, TestAdminLoginFilter>();
        }));
    }

    public async Task InitializeAsync()
    {
        _ = _factory.Server;
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<LeagueDbContext>();
        await db.Database.ExecuteSqlRawAsync(
            "TRUNCATE league.seasons, league.opt_outs, league.person_ranks, league.family_requests, league.wca_reminders, league.competition_reminders, league.wca_matches CASCADE");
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
    private readonly Dictionary<Guid, string> _emails = [];

    private async Task<(Guid Id, string WcaId)> MemberAsync(string name, int rank, DateTimeOffset? memberSince = null, bool member = true)
    {
        var wcaId = "2099" + Letters() + "01";
        var email = AuthHost.NewEmail();
        var id = await InScope(async sp =>
        {
            var result = await sp.GetRequiredService<IIdentityApi>().RegisterAsync(
                new RegisterAccountRequest("Liga", name, email, AuthHost.Password), signIn: false);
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
        _emails[id] = email;
        _wca.PersonRanks[wcaId] = new WcaPersonRanks(
            $"Liga {name}",
            new Dictionary<string, WcaEventRanks>
            {
                ["333"] = new(rank, rank - 1),
                ["222"] = new(rank, rank - 1),
            },
            new Dictionary<string, WcaEventRecord>
            {
                ["333"] = new(rank * 10, rank - 1, null, rank * 12, rank, null),
                ["222"] = new(rank * 5, rank - 1, null, rank * 6, rank, null),
            },
            CompetitionCount: 5);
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

    private ApiClient NewClient() => new(_factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        HandleCookies = false,
        AllowAutoRedirect = false,
    }));

    private async Task<ApiClient> AdminAsync(string roles = AdminAuth.RoleBoard)
    {
        var client = NewClient();
        Assert.Equal(HttpStatusCode.NoContent, (await client.GetAsync($"/__test/admin-login?email=junta@example.test&roles={roles}&accountId={Guid.NewGuid()}")).StatusCode);
        var csrf = await client.GetAsync("/api/admin/csrf");
        if (csrf.IsSuccessStatusCode)
        {
            client.SetCsrfToken((await ApiClient.JsonAsync(csrf)).GetProperty("token").GetString()!);
        }

        return client;
    }

    /// <summary>Waits for a background league job (in-process scheduler in tests) and returns its final view.</summary>
    private static async Task<JsonElement> JobAsync(ApiClient admin, HttpResponseMessage accepted)
    {
        Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
        var id = (await ApiClient.JsonAsync(accepted)).GetProperty("id").GetString();
        for (var i = 0; i < 200; i++)
        {
            var job = await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/league/jobs/{id}"));
            if (job.GetProperty("status").GetString() is "succeeded" or "failed")
            {
                return job;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("League job did not finish.");
    }

    private static async Task WaitIdleAsync(ApiClient admin, string seasonId)
    {
        for (var i = 0; i < 200; i++)
        {
            var detail = await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/league/seasons/{seasonId}"));
            var last = detail.GetProperty("lastJob");
            if (last.ValueKind == JsonValueKind.Null || last.GetProperty("status").GetString() is "succeeded" or "failed")
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("League job did not finish.");
    }

    [Fact]
    public async Task The_board_runs_a_season_through_the_panel_api()
    {
        var people = new List<(Guid Id, string WcaId)>();
        for (var i = 1; i <= 5; i++)
        {
            people.Add(await MemberAsync("Panel" + (char)('A' + i), i * 100));
        }

        var admin = await AdminAsync();
        var code = "p-" + Letters().ToLowerInvariant();
        var body = new
        {
            code,
            name = "Liga panel",
            startsOn = Today.AddDays(-10),
            endsOn = Today.AddDays(100),
            maxPerDivision = 4,
            maxPoints = 2,
            familyMaxPoints = 3,
            events = new[] { "333", "222" },
            familyEvents = new[] { "333" },
        };
        var bad = await admin.PostAsync("/api/admin/league/seasons", body with { maxPoints = 4 });
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var problem = await ApiClient.JsonAsync(bad);
        Assert.Equal("max_points_out_of_range", problem.GetProperty("code").GetString());
        Assert.StartsWith("Los puntos máximos", problem.GetProperty("title").GetString(), StringComparison.Ordinal);

        var created = await admin.PostAsync("/api/admin/league/seasons", body);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        var seasonId = (await ApiClient.JsonAsync(created)).GetProperty("id").GetString()!;
        var url = $"/api/admin/league/seasons/{seasonId}";

        // Start: proposal in the background, then confirm.
        var proposal = await JobAsync(admin, await admin.PostAsync($"{url}/start-proposal", new { rebalance = false }));
        Assert.Equal("succeeded", proposal.GetProperty("status").GetString());
        var detail = await ApiClient.JsonAsync(await admin.GetAsync(url));
        Assert.Equal([5], detail.GetProperty("divisionSizes").EnumerateArray().Select(x => x.GetInt32()));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{url}/start")).StatusCode);

        // A silver competition: invalid category refused, then processed.
        var compId = "LigaPanel" + Letters(6) + "2099";
        _wca.Add(Competition(compId, Today.AddDays(-3)));
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PutAsync($"{url}/competitions/{compId}", new { category = "platinum" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"{url}/competitions/{compId}", new { category = "silver" })).StatusCode);
        var candidates = await ApiClient.JsonAsync(await admin.GetAsync($"{url}/candidates"));
        Assert.Contains(candidates.EnumerateArray(), c => c.GetProperty("id").GetString() == compId && c.GetProperty("added").GetBoolean());

        var early = await JobAsync(admin, await admin.PostAsync($"{url}/competitions/{compId}/process", new { refresh = false }));
        Assert.Equal(("failed", "results_not_published"), (early.GetProperty("status").GetString(), early.GetProperty("errorCode").GetString()));
        _wca.Results[compId] = [.. people.Select((p, i) => new WcaResult("333", "f", i + 1, p.WcaId))];
        var processed = await JobAsync(admin, await admin.PostAsync($"{url}/competitions/{compId}/process", new { refresh = false }));
        Assert.Equal("succeeded", processed.GetProperty("status").GetString());

        var results = await ApiClient.JsonAsync(await admin.GetAsync($"{url}/competitions/{compId}/results"));
        Assert.Equal([4, 2, 0, 0, 0], results.EnumerateArray().Select(r => r.GetProperty("points").GetInt32())); // X = 2, silver × 2
        var participants = await ApiClient.JsonAsync(await admin.GetAsync($"{url}/participants"));
        Assert.Equal(4, participants.EnumerateArray().First().GetProperty("points").GetInt32());

        // Changing the category of a processed competition recomputes its points at once (a process job).
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"{url}/competitions/{compId}", new { category = "gold" })).StatusCode);
        await WaitIdleAsync(admin, seasonId);
        results = await ApiClient.JsonAsync(await admin.GetAsync($"{url}/competitions/{compId}/results"));
        Assert.Equal([6, 3, 0, 0, 0], results.EnumerateArray().Select(r => r.GetProperty("points").GetInt32()));
        var gold = (await ApiClient.JsonAsync(await admin.GetAsync(url))).GetProperty("competitions").EnumerateArray().Single(c => c.GetProperty("competitionId").GetString() == compId);
        Assert.False(gold.GetProperty("rescorePending").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PutAsync($"{url}/competitions/{compId}", new { category = "silver" })).StatusCode);
        await WaitIdleAsync(admin, seasonId);

        // Public pages: standings (current season by default), cache header, competition results, bad track.
        using (var anonymous = NewClient())
        {
            var standingsResponse = await anonymous.GetAsync("/api/league/standings");
            Assert.Equal(HttpStatusCode.OK, standingsResponse.StatusCode);
            Assert.Equal("public, max-age=300", standingsResponse.Headers.CacheControl?.ToString());
            var standings = await ApiClient.JsonAsync(standingsResponse);
            Assert.Equal(code, standings.GetProperty("season").GetProperty("code").GetString());
            var first = standings.GetProperty("divisions")[0].GetProperty("rows")[0];
            Assert.Equal((people[0].WcaId, 4, 1), (first.GetProperty("wcaId").GetString(), first.GetProperty("points").GetInt32(), first.GetProperty("rank").GetInt32()));
            Assert.Equal("Liga PanelB", first.GetProperty("name").GetString()); // the public WCA name
            Assert.True(standings.GetProperty("competitions")[0].GetProperty("processed").GetBoolean());

            var compResults = await ApiClient.JsonAsync(await anonymous.GetAsync($"/api/league/seasons/{code}/competitions/{compId}"));
            Assert.Equal([4, 2, 0, 0, 0], compResults.GetProperty("divisions")[0].GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("points").GetInt32()));
            Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.GetAsync("/api/league/standings?track=other")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await anonymous.GetAsync("/api/league/standings?season=nope")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/me/league")).StatusCode);
        }

        // Mi cuenta: the first sees their division, rank, points and the competition.
        using (var member = NewClient())
        {
            Assert.Equal(HttpStatusCode.OK, (await member.LoginAsync(_emails[people[0].Id], AuthHost.Password)).StatusCode);
            var mine = await ApiClient.JsonAsync(await member.GetAsync("/api/me/league"));
            Assert.Equal(("participating", 1, 1, 4), (mine.GetProperty("status").GetString(), mine.GetProperty("division").GetInt32(), mine.GetProperty("rank").GetInt32(), mine.GetProperty("points").GetInt32()));
            Assert.Equal(compId, mine.GetProperty("results")[0].GetProperty("competitionId").GetString());
        }

        // Adjustment with a reason.
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync($"{url}/adjustments", new { accountId = people[4].Id, points = 3, reason = "x" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{url}/adjustments", new { accountId = people[4].Id, points = 3, reason = "Penalización anulada" })).StatusCode);
        var adjustments = await ApiClient.JsonAsync(await admin.GetAsync($"{url}/adjustments"));
        Assert.Equal("Penalización anulada", adjustments.EnumerateArray().Single().GetProperty("reason").GetString());

        // "No participa": the first leaves the season and the rest are rescored (the second now wins the 4 points).
        // "No participa": refused while an action of the running season is in progress (the rescore must be queued at once).
        var busy = await InScope(async sp =>
        {
            var db = sp.GetRequiredService<LeagueDbContext>();
            var job = new LeagueJob { Id = Guid.CreateVersion7(), SeasonId = Guid.Parse(seasonId), Kind = LeagueJobKind.Rescore, CreatedAt = DateTimeOffset.UtcNow };
            db.Jobs.Add(job);
            await db.SaveChangesAsync();
            return job.Id;
        });
        var refused = await admin.PostAsync("/api/admin/league/opt-outs", new { wcaId = people[0].WcaId });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("league_job_running", (await ApiClient.JsonAsync(refused)).GetProperty("code").GetString());
        await InScope(sp => sp.GetRequiredService<LeagueDbContext>().Jobs.Where(j => j.Id == busy).ExecuteDeleteAsync());

        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync("/api/admin/league/opt-outs", new { wcaId = "2099ZZZZ99" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync("/api/admin/league/opt-outs", new { wcaId = people[0].WcaId })).StatusCode);
        await WaitIdleAsync(admin, seasonId);
        participants = await ApiClient.JsonAsync(await admin.GetAsync($"{url}/participants"));
        Assert.DoesNotContain(participants.EnumerateArray(), p => p.GetProperty("wcaId").GetString() == people[0].WcaId);
        results = await ApiClient.JsonAsync(await admin.GetAsync($"{url}/competitions/{compId}/results"));
        Assert.Equal(4, results.EnumerateArray().Single(r => r.GetProperty("wcaId").GetString() == people[1].WcaId).GetProperty("points").GetInt32());
        var optOuts = await ApiClient.JsonAsync(await admin.GetAsync("/api/admin/league/opt-outs"));
        Assert.Contains(optOuts.EnumerateArray(), o => o.GetProperty("accountId").GetGuid() == people[0].Id);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/admin/league/opt-outs/{people[0].Id}")).StatusCode);

        // Close.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"{url}/close")).StatusCode);
        var close = await JobAsync(admin, await admin.PostAsync($"{url}/close-proposal"));
        Assert.Equal("succeeded", close.GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{url}/close")).StatusCode);
        Assert.Equal("closed", (await ApiClient.JsonAsync(await admin.GetAsync(url))).GetProperty("status").GetString());

        // Only the board.
        var editor = await AdminAsync(AdminAuth.RoleContentEditor);
        Assert.Equal(HttpStatusCode.Forbidden, (await editor.GetAsync("/api/admin/league/seasons")).StatusCode);
    }

    private static readonly string[] OnlyCube = ["333"];

    [Fact]
    public async Task The_standings_export_lists_both_tracks_as_csv()
    {
        var people = new List<(Guid Id, string WcaId)>();
        for (var i = 1; i <= 3; i++)
        {
            people.Add(await MemberAsync("Export" + (char)('A' + i), i * 100));
        }

        var admin = await AdminAsync();
        var code = "e-" + Letters().ToLowerInvariant();
        var created = await admin.PostAsync("/api/admin/league/seasons", new
        {
            code,
            name = "Liga export",
            startsOn = Today.AddDays(-10),
            endsOn = Today.AddDays(100),
            maxPerDivision = 4,
            maxPoints = 2,
            familyMaxPoints = 3,
            events = OnlyCube,
            familyEvents = OnlyCube,
        });
        var url = $"/api/admin/league/seasons/{(await ApiClient.JsonAsync(created)).GetProperty("id").GetString()}";
        await JobAsync(admin, await admin.PostAsync($"{url}/start-proposal", new { rebalance = false }));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{url}/start")).StatusCode);
        var compId = "LigaExport" + Letters(6) + "2099";
        _wca.Add(Competition(compId, Today.AddDays(-3)));
        _wca.Results[compId] = [.. people.Select((p, i) => new WcaResult("333", "f", i + 1, p.WcaId))];
        await admin.PutAsync($"{url}/competitions/{compId}", new { category = "bronze" });
        await JobAsync(admin, await admin.PostAsync($"{url}/competitions/{compId}/process", new { refresh = false }));

        var response = await admin.PostAsync($"{url}/export");
        Assert.Equal("text/csv", response.Content.Headers.ContentType?.MediaType);
        var csv = await response.Content.ReadAsStringAsync();
        Assert.StartsWith("División;Puesto;Nombre;WCA ID;Puntos;Empate;Movimiento", csv.TrimStart('\uFEFF'), StringComparison.Ordinal);
        Assert.Contains($"División 1;1;Liga ExportB;{people[0].WcaId};2;;", csv, StringComparison.Ordinal);
        Assert.Contains($"División 1;2;Liga ExportC;{people[1].WcaId};1;;", csv, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Familiares_requests_go_from_mi_cuenta_to_the_board_and_back()
    {
        var people = new List<(Guid Id, string WcaId)>();
        for (var i = 1; i <= 4; i++)
        {
            people.Add(await MemberAsync("Fam" + (char)('A' + i), i * 100));
        }

        var outsider = await MemberAsync("FamNoSocio", 900, member: false);
        var admin = await AdminAsync();
        var code = "f-" + Letters().ToLowerInvariant();
        var created = await admin.PostAsync("/api/admin/league/seasons", new
        {
            code,
            name = "Liga familiares",
            startsOn = Today.AddDays(-10),
            endsOn = Today.AddDays(100),
            maxPerDivision = 4,
            maxPoints = 2,
            familyMaxPoints = 3,
            events = OnlyCube,
            familyEvents = OnlyCube,
        });
        var seasonId = (await ApiClient.JsonAsync(created)).GetProperty("id").GetString()!;
        var url = $"/api/admin/league/seasons/{seasonId}";
        await JobAsync(admin, await admin.PostAsync($"{url}/start-proposal", new { rebalance = false }));
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{url}/start")).StatusCode);
        var compId = "LigaFam" + Letters(6) + "2099";
        _wca.Add(Competition(compId, Today.AddDays(-3)));
        _wca.Results[compId] = [.. people.Select((p, i) => new WcaResult("333", "f", i + 1, p.WcaId))];
        await admin.PutAsync($"{url}/competitions/{compId}", new { category = "bronze" });
        await JobAsync(admin, await admin.PostAsync($"{url}/competitions/{compId}/process", new { refresh = false }));
        const string requests = "/api/admin/league/family-requests";

        // The fourth asks to join from "Mi cuenta".
        var d = people[3];
        using (var member = NewClient())
        {
            Assert.Equal(HttpStatusCode.OK, (await member.LoginAsync(_emails[d.Id], AuthHost.Password)).StatusCode);
            var family = (await ApiClient.JsonAsync(await member.GetAsync("/api/me/league"))).GetProperty("family");
            Assert.False(family.GetProperty("inFamily").GetBoolean());
            Assert.Equal(JsonValueKind.Null, family.GetProperty("blocked").ValueKind);
            var wrong = await member.PostAsync("/api/me/league/family-request", new { kind = "leave" });
            Assert.Equal("family_request_invalid", (await ApiClient.JsonAsync(wrong)).GetProperty("code").GetString());
            Assert.Equal(HttpStatusCode.BadRequest, (await member.PostAsync("/api/me/league/family-request", new { kind = "join", comment = new string('x', 501) })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await member.PostAsync("/api/me/league/family-request", new { kind = "join", comment = "Madre de un socio" })).StatusCode);
            var again = await member.PostAsync("/api/me/league/family-request", new { kind = "join" });
            Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
            family = (await ApiClient.JsonAsync(await member.GetAsync("/api/me/league"))).GetProperty("family");
            Assert.Equal(("pending", "join"), (family.GetProperty("blocked").GetString(), family.GetProperty("pending").GetProperty("kind").GetString()));
        }

        // The board sees it with the WCA profile and the level it would have.
        var inbox = await ApiClient.JsonAsync(await admin.GetAsync(requests));
        var item = inbox.GetProperty("items").EnumerateArray().Single(r => r.GetProperty("accountId").GetGuid() == d.Id);
        Assert.Equal(("pending", "Madre de un socio", 0), (item.GetProperty("status").GetString(), item.GetProperty("comment").GetString(), inbox.GetProperty("familyParticipants").GetInt32()));
        var requestId = item.GetProperty("id").GetString();
        var detail = await ApiClient.JsonAsync(await admin.GetAsync($"{requests}/{requestId}"));
        Assert.True(detail.GetProperty("isMember").GetBoolean());
        Assert.Equal(("standard", 1), (detail.GetProperty("league").GetProperty("track").GetString(), detail.GetProperty("league").GetProperty("division").GetInt32()));
        var profile = detail.GetProperty("profile");
        Assert.Equal((5, 2099), (profile.GetProperty("competitionCount").GetInt32(), profile.GetProperty("firstYear").GetInt32()));
        Assert.Equal(("333", true, 4000), (profile.GetProperty("events")[0].GetProperty("eventId").GetString(), profile.GetProperty("events")[0].GetProperty("family").GetBoolean(), profile.GetProperty("events")[0].GetProperty("singleBest").GetInt32()));
        Assert.Equal((1, 1), (profile.GetProperty("level").GetProperty("position").GetInt32(), profile.GetProperty("level").GetProperty("of").GetInt32()));
        Assert.Contains(detail.GetProperty("seasons").EnumerateArray(), s => s.GetProperty("id").GetString() == seasonId && s.GetProperty("status").GetString() == "running");

        // Approved for the running season: the track changes at once, the season is rescored and the member is told.
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"{requests}/{requestId}/approve", new { seasonId = Guid.NewGuid() })).StatusCode);
        var approved = await admin.PostAsync($"{requests}/{requestId}/approve", new { seasonId });
        Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
        Assert.Equal(seasonId, (await ApiClient.JsonAsync(approved)).GetProperty("rescoreSeasonId").GetString());
        await WaitIdleAsync(admin, seasonId);
        var participants = await ApiClient.JsonAsync(await admin.GetAsync($"{url}/participants"));
        var moved = participants.EnumerateArray().Single(p => p.GetProperty("wcaId").GetString() == d.WcaId);
        Assert.Equal("family", moved.GetProperty("track").GetString());
        var results = await ApiClient.JsonAsync(await admin.GetAsync($"{url}/competitions/{compId}/results"));
        Assert.DoesNotContain(results.EnumerateArray(), r => r.GetProperty("wcaId").GetString() == d.WcaId && r.GetProperty("track").GetString() == "standard");
        Assert.Equal(HttpStatusCode.Conflict, (await admin.PostAsync($"{requests}/{requestId}/approve", new { seasonId })).StatusCode);
        var mail = await _mail.WaitForAsync(_emails[d.Id], m => m.Subject.Contains("aprobada", StringComparison.Ordinal));
        Assert.Contains("desde la temporada Liga familiares", mail.TextBody, StringComparison.Ordinal);

        // Asking to leave, rejected with a reason.
        using (var member = NewClient())
        {
            Assert.Equal(HttpStatusCode.OK, (await member.LoginAsync(_emails[d.Id], AuthHost.Password)).StatusCode);
            var family = (await ApiClient.JsonAsync(await member.GetAsync("/api/me/league"))).GetProperty("family");
            Assert.True(family.GetProperty("inFamily").GetBoolean());
            Assert.Equal("approved", family.GetProperty("last").GetProperty("status").GetString());
            Assert.Equal(HttpStatusCode.NoContent, (await member.PostAsync("/api/me/league/family-request", new { kind = "leave" })).StatusCode);
            var leaveId = (await ApiClient.JsonAsync(await admin.GetAsync(requests))).GetProperty("items")[0].GetProperty("id").GetString();
            Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync($"{requests}/{leaveId}/reject", new { reason = "x" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{requests}/{leaveId}/reject", new { reason = "Hasta final de temporada" })).StatusCode);
            var rejected = await _mail.WaitForAsync(_emails[d.Id], m => m.Subject.Contains("rechazada", StringComparison.Ordinal));
            Assert.Contains("Hasta final de temporada", rejected.TextBody, StringComparison.Ordinal);
            family = (await ApiClient.JsonAsync(await member.GetAsync("/api/me/league"))).GetProperty("family");
            Assert.Equal(("rejected", "Hasta final de temporada"), (family.GetProperty("last").GetProperty("status").GetString(), family.GetProperty("last").GetProperty("reason").GetString()));
        }

        // The third asks, withdraws, asks again and is approved for the next season (not started): nothing moves now.
        var c = people[2];
        using (var member = NewClient())
        {
            Assert.Equal(HttpStatusCode.OK, (await member.LoginAsync(_emails[c.Id], AuthHost.Password)).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await member.PostAsync("/api/me/league/family-request", new { kind = "join" })).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await member.DeleteAsync("/api/me/league/family-request")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await member.DeleteAsync("/api/me/league/family-request")).StatusCode);
            Assert.Equal(HttpStatusCode.NoContent, (await member.PostAsync("/api/me/league/family-request", new { kind = "join" })).StatusCode);
        }

        var next = await admin.PostAsync("/api/admin/league/seasons", new
        {
            code = code + "-2",
            name = "Liga familiares 2",
            startsOn = Today.AddDays(101),
            endsOn = Today.AddDays(400),
            maxPerDivision = 4,
            maxPoints = 2,
            familyMaxPoints = 3,
            events = OnlyCube,
            familyEvents = OnlyCube,
        });
        var nextId = (await ApiClient.JsonAsync(next)).GetProperty("id").GetString()!;
        var cRequest = (await ApiClient.JsonAsync(await admin.GetAsync(requests))).GetProperty("items").EnumerateArray()
            .Single(r => r.GetProperty("accountId").GetGuid() == c.Id && r.GetProperty("status").GetString() == "pending");
        var nextApproval = await ApiClient.JsonAsync(await admin.PostAsync($"{requests}/{cRequest.GetProperty("id").GetString()}/approve", new { seasonId = nextId }));
        Assert.Equal(JsonValueKind.Null, nextApproval.GetProperty("rescoreSeasonId").ValueKind);
        participants = await ApiClient.JsonAsync(await admin.GetAsync($"{url}/participants"));
        Assert.Equal("standard", participants.EnumerateArray().Single(p => p.GetProperty("wcaId").GetString() == c.WcaId).GetProperty("track").GetString());

        // Its start proposal puts both in Familiares (the fourth carries over, the third by the approval).
        await JobAsync(admin, await admin.PostAsync($"/api/admin/league/seasons/{nextId}/start-proposal", new { rebalance = false }));
        var nextParticipants = await ApiClient.JsonAsync(await admin.GetAsync($"/api/admin/league/seasons/{nextId}/participants"));
        foreach (var wcaId in new[] { c.WcaId, d.WcaId })
        {
            Assert.Equal("family", nextParticipants.EnumerateArray().Single(p => p.GetProperty("wcaId").GetString() == wcaId).GetProperty("track").GetString());
        }

        // Only members with a WCA ID can ask.
        using (var member = NewClient())
        {
            Assert.Equal(HttpStatusCode.OK, (await member.LoginAsync(_emails[outsider.Id], AuthHost.Password)).StatusCode);
            var family = (await ApiClient.JsonAsync(await member.GetAsync("/api/me/league"))).GetProperty("family");
            Assert.Equal("not_a_member", family.GetProperty("blocked").GetString());
            var refused = await member.PostAsync("/api/me/league/family-request", new { kind = "join" });
            Assert.Equal("not_a_member", (await ApiClient.JsonAsync(refused)).GetProperty("code").GetString());
        }
        // Erasing the account deletes its Familiares requests (comment and reason with them) through the Membership outbox;
        // the scoring data stays.
        Assert.True(await InScope(sp => sp.GetRequiredService<LeagueDbContext>().FamilyRequests.AnyAsync(r => r.AccountId == d.Id)));
        await InScope(sp => sp.GetRequiredService<Ams.Membership.Privacy.AccountErasureService>()
            .EraseAsync(d.Id, Ams.Membership.Privacy.ErasureSources.Admin, "prueba", CancellationToken.None));
        await InScope(async sp =>
        {
            var type = $"{typeof(Ams.Membership.Contracts.AccountErased).FullName}, {typeof(Ams.Membership.Contracts.AccountErased).Assembly.GetName().Name}";
            var messages = await sp.GetRequiredService<MembershipDbContext>().Set<Ams.SharedKernel.Outbox.OutboxMessage>().AsNoTracking()
                .Where(m => m.Type == type).ToListAsync();
            var message = messages.Single(m => m.Payload.Contains(d.Id.ToString(), StringComparison.Ordinal));
            await Ams.SharedKernel.Outbox.OutboxMessageHandler.HandleAsync(
                message, sp.GetRequiredService<Ams.SharedKernel.Domain.IDomainEventPublisher>(), CancellationToken.None);
            return true;
        });
        Assert.False(await InScope(sp => sp.GetRequiredService<LeagueDbContext>().FamilyRequests.AnyAsync(r => r.AccountId == d.Id)));
        Assert.True(await InScope(sp => sp.GetRequiredService<LeagueDbContext>().Participants.AnyAsync(p => p.AccountId == d.Id)));
    }

    [Fact]
    public async Task The_nightly_job_adds_madrid_competitions_follows_the_accounts_and_scores_finished_competitions()
    {
        var p = new List<(Guid Id, string WcaId)>();
        for (var i = 1; i <= 6; i++)
        {
            p.Add(await MemberAsync("Noche" + (char)('A' + i), i * 100));
        }

        var code = "n-" + Letters().ToLowerInvariant();
        var seasonId = await InScope(async sp =>
            (await sp.GetRequiredService<SeasonSetupService>().CreateAsync(Input(code, Today.AddDays(-10), Today.AddDays(100)), default)).Value);
        Assert.True((await InScope(sp => sp.GetRequiredService<SeasonSetupService>().ProposeStartAsync(seasonId, rebalance: false, default))).IsSuccess);
        Assert.True((await InScope(sp => sp.GetRequiredService<SeasonSetupService>().ConfirmStartAsync(seasonId, default))).IsSuccess);

        // Madrid competitions known to the competitions module: one held five days ago, one the board takes out, one to come,
        // and one that started the day before the season (it ends inside it, but only the start date counts).
        string past = "Noche" + Letters(6) + "2099", removed = "Quita" + Letters(6) + "2099", future = "Pronto" + Letters(6) + "2099";
        var before = "Antes" + Letters(6) + "2099";
        _wca.Add(Competition(before, Today.AddDays(-11)));
        await InScope(sp => sp.GetRequiredService<ICompetitionsApi>().GetCompetitionAsync(before, fetchIfUnknown: true, default));
        _wca.Add(Competition(past, Today.AddDays(-5)));
        _wca.Add(Competition(removed, Today.AddDays(-4)));
        _wca.Add(Competition(future, Today.AddDays(20)));
        Assert.True((await InScope(sp => sp.GetRequiredService<SeasonSetupService>()
            .SetCompetitionAsync(seasonId, removed, CompetitionCategory.Silver, default))).IsSuccess);
        Assert.True((await InScope(sp => sp.GetRequiredService<SeasonSetupService>().RemoveCompetitionAsync(seasonId, removed, default))).IsSuccess);
        await InScope(sp => sp.GetRequiredService<ICompetitionsApi>().GetCompetitionAsync(past, fetchIfUnknown: true, default));
        await InScope(sp => sp.GetRequiredService<ICompetitionsApi>().GetCompetitionAsync(future, fetchIfUnknown: true, default));

        // After the start: a member since before the competition (best SOR AMS), a recent member, a participant loses the WCA ID.
        var early = await MemberAsync("Temprano", 50, memberSince: Now.AddDays(-20));
        var recent = await MemberAsync("Reciente", 700, memberSince: Now.AddDays(-2));
        await InScope(sp => sp.GetRequiredService<IdentityDbContext>().Accounts.Where(a => a.Id == p[5].Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.WcaId, (string?)null)));

        await InScope(sp => sp.GetRequiredService<LeagueNightlyService>().AddMadridCompetitionsAsync(default));
        var comps = await InScope(sp => sp.GetRequiredService<LeagueDbContext>().SeasonCompetitions.AsNoTracking()
            .Where(c => c.SeasonId == seasonId).ToDictionaryAsync(c => c.CompetitionId));
        Assert.Equal((1, 1), (comps[past].Category, comps[future].Category)); // Bronce by default
        Assert.DoesNotContain(removed, comps.Keys);
        Assert.DoesNotContain(before, comps.Keys);

        // First night: joins and leaves, then the finished competition is scored (Bronce): the early member counts, the
        // recent one does not (not a member on its first day).
        _wca.Results[past] = [.. new[] { early.WcaId, p[0].WcaId, recent.WcaId, p[5].WcaId }.Select((w, i) => new WcaResult("333", "1", i + 1, w))];
        var first = await InScope(sp => sp.GetRequiredService<LeagueNightlyService>().RunAsync(seasonId, default));
        Assert.True(first.IsSuccess);
        Assert.Equal((2, 1), (first.Value.Joined, first.Value.Left));
        Assert.True(first.Value.Processed >= 1);
        var participants = await InScope(sp => sp.GetRequiredService<LeagueDbContext>().Participants.AsNoTracking()
            .Where(x => x.SeasonId == seasonId).ToDictionaryAsync(x => x.AccountId));
        Assert.DoesNotContain(p[5].Id, participants.Keys);
        Assert.Equal(("mid_season_join", 1), (participants[early.Id].JoinedAs, participants[early.Id].Division));
        Assert.Equal(2, participants[recent.Id].Division); // worse than everyone: the last division
        Assert.True(await InScope(sp => sp.GetRequiredService<LeagueDbContext>().SorAmsSnapshots
            .AnyAsync(s => s.SeasonId == seasonId && s.AccountId == early.Id && s.Kind == "mid_season_join")));
        foreach (var who in new[] { early, recent })
        {
            var mail = await _mail.WaitForAsync(_emails[who.Id], m => m.Subject == "Ya participas en la Liga AMS");
            Assert.Contains(who == early ? "en la división 1" : "en la división 2", mail.TextBody, StringComparison.Ordinal);
        }

        Task<Dictionary<Guid, CompetitionResultRow>> PastResultsAsync() => InScope(sp => sp.GetRequiredService<LeagueDbContext>().CompetitionResults.AsNoTracking()
            .Where(r => r.SeasonId == seasonId && r.CompetitionId == past).ToDictionaryAsync(r => r.AccountId));
        var results = await PastResultsAsync();
        Assert.Equal((1, 2), (results[early.Id].DivisionPosition, results[early.Id].Points));
        Assert.DoesNotContain(recent.Id, results.Keys);
        Assert.DoesNotContain(p[5].Id, results.Keys);

        // The board makes it Oro after it was processed: marked for recomputing (the panel queues a job at once; when it
        // cannot, the next night does it).
        var changed = await InScope(sp => sp.GetRequiredService<SeasonSetupService>().SetCompetitionAsync(seasonId, past, CompetitionCategory.Gold, default));
        Assert.True(changed.Value);
        Assert.False((await InScope(sp => sp.GetRequiredService<SeasonSetupService>().SetCompetitionAsync(seasonId, future, CompetitionCategory.Bronze, default))).Value);
        var second = await InScope(sp => sp.GetRequiredService<LeagueNightlyService>().RunAsync(seasonId, default));
        Assert.Equal((0, 0, 1), (second.Value.Joined, second.Value.Left, second.Value.Processed));
        Assert.Equal(6, (await PastResultsAsync())[early.Id].Points);
        Assert.False(await InScope(sp => sp.GetRequiredService<LeagueDbContext>().SeasonCompetitions
            .AnyAsync(c => c.SeasonId == seasonId && c.RescorePending)));

        // A third night has nothing to do; the recurring entry point queues it as a league job.
        await InScope(async sp =>
        {
            await sp.GetRequiredService<ILeagueApi>().RunNightlyAsync(default);
            return true;
        });
        LeagueJob? job = null;
        for (var i = 0; i < 200 && job?.Status is not ("succeeded" or "failed"); i++)
        {
            await Task.Delay(50);
            job = await InScope(sp => sp.GetRequiredService<LeagueDbContext>().Jobs.AsNoTracking()
                .Where(j => j.SeasonId == seasonId && j.Kind == "nightly").FirstOrDefaultAsync());
        }

        Assert.Equal("succeeded", job?.Status);
        using var summary = JsonDocument.Parse(job!.Summary!);
        Assert.Equal((0, 0), (summary.RootElement.GetProperty("processed").GetInt32(), summary.RootElement.GetProperty("joined").GetInt32()));
    }

    [Fact]
    public async Task Members_without_a_wca_id_are_reminded_after_a_madrid_competition_and_told_about_name_matches()
    {
        // A member with no WCA account, one whose WCA account waits for its ID, and a newcomer of the competition named like the first.
        var unlinked = await MemberAsync("Sinwca" + Letters(), 100);
        var waiting = await MemberAsync("Espera" + Letters(), 100);
        await InScope(async sp =>
        {
            var accounts = sp.GetRequiredService<IdentityDbContext>().Accounts;
            await accounts.Where(a => a.Id == unlinked.Id).ExecuteUpdateAsync(s => s.SetProperty(a => a.WcaId, (string?)null));
            return await accounts.Where(a => a.Id == waiting.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.WcaId, (string?)null).SetProperty(a => a.WcaUserId, 900_000 + Random.Shared.Next(99_999)));
        });
        var lastName = await InScope(sp => sp.GetRequiredService<IdentityDbContext>().Accounts.Where(a => a.Id == unlinked.Id).Select(a => a.LastName).SingleAsync());

        var start = Today.AddDays(-5);
        var compId = "Aviso" + Letters(6) + "2099";
        var newcomer = start.Year + Letters() + "01";
        var veteran = "2010" + Letters() + "01";
        _wca.Add(Competition(compId, start));
        _wca.Results[compId] = [new WcaResult("333", "f", 1, newcomer), new WcaResult("333", "f", 2, veteran)];
        _wca.PersonRanks[newcomer] = new WcaPersonRanks($"Liga {lastName} (新人)", new Dictionary<string, WcaEventRanks> { ["333"] = new(9000, 8000) });
        _wca.PersonRanks[veteran] = new WcaPersonRanks($"Liga {lastName}", new Dictionary<string, WcaEventRanks> { ["333"] = new(10, 9) });
        await InScope(sp => sp.GetRequiredService<ICompetitionsApi>().GetCompetitionAsync(compId, fetchIfUnknown: true, default));

        var night = await InScope(sp => sp.GetRequiredService<WcaReminderService>().RunNightlyAsync(default));
        Assert.True(night.Reminded >= 1);
        var reminder = await _mail.WaitForAsync(_emails[unlinked.Id], m => m.Subject == "Vincula tu cuenta de la WCA para sumar puntos en la Liga AMS");
        Assert.Contains("Si has competido en ", reminder.TextBody, StringComparison.Ordinal); // one a day: the latest Madrid competition
        var match = await _mail.WaitForAsync(_emails[unlinked.Id], m => m.Subject == "¿Eres tú? Vincula tu cuenta de la WCA");
        Assert.Contains(newcomer, match.TextBody, StringComparison.Ordinal);
        Assert.DoesNotContain(veteran, match.TextBody, StringComparison.Ordinal); // an older WCA ID is not new
        Assert.False(await InScope(sp => sp.GetRequiredService<LeagueDbContext>().WcaReminders.AnyAsync(r => r.AccountId == waiting.Id)));

        // A second night does nothing more for that competition.
        await InScope(sp => sp.GetRequiredService<WcaReminderService>().RunNightlyAsync(default));
        Assert.Equal(1, await InScope(sp => sp.GetRequiredService<LeagueDbContext>().WcaReminders.CountAsync(r => r.AccountId == unlinked.Id)));
        Assert.Equal(1, await InScope(sp => sp.GetRequiredService<LeagueDbContext>().WcaMatches.CountAsync(m => m.AccountId == unlinked.Id)));

        // The panel lists both groups and the match; a reminder by hand the same day is skipped; the match can be dismissed.
        var admin = await AdminAsync();
        var pending = await ApiClient.JsonAsync(await admin.GetAsync("/api/admin/league/wca-pending"));
        Assert.Contains(pending.GetProperty("withoutWcaAccount").EnumerateArray(), m => m.GetProperty("accountId").GetGuid() == unlinked.Id && m.GetProperty("lastReminderAt").ValueKind == JsonValueKind.String);
        Assert.Contains(pending.GetProperty("waitingWcaId").EnumerateArray(), m => m.GetProperty("accountId").GetGuid() == waiting.Id);
        var item = pending.GetProperty("matches").EnumerateArray().Single(m => m.GetProperty("accountId").GetGuid() == unlinked.Id);
        Assert.Equal((newcomer, compId), (item.GetProperty("wcaId").GetString(), item.GetProperty("competitionName").GetString()));
        var sent = await ApiClient.JsonAsync(await admin.PostAsync("/api/admin/league/wca-pending/remind", new { accountIds = new[] { unlinked.Id, waiting.Id } }));
        Assert.Equal((0, 1), (sent.GetProperty("sent").GetInt32(), sent.GetProperty("skipped").GetInt32())); // the waiting one is not a target
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync($"/api/admin/league/wca-pending/matches/{item.GetProperty("id").GetString()}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.DeleteAsync($"/api/admin/league/wca-pending/matches/{item.GetProperty("id").GetString()}")).StatusCode);
        pending = await ApiClient.JsonAsync(await admin.GetAsync("/api/admin/league/wca-pending"));
        Assert.DoesNotContain(pending.GetProperty("matches").EnumerateArray(), m => m.GetProperty("accountId").GetGuid() == unlinked.Id);

        // Once the member links a WCA ID the nightly job forgets the match.
        await InScope(sp => sp.GetRequiredService<IdentityDbContext>().Accounts.Where(a => a.Id == unlinked.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.WcaId, newcomer)));
        await InScope(sp => sp.GetRequiredService<WcaReminderService>().RunNightlyAsync(default));
        Assert.False(await InScope(sp => sp.GetRequiredService<LeagueDbContext>().WcaMatches.AnyAsync(m => m.AccountId == unlinked.Id)));
    }

    private Task<int> SnapshotsAsync(
string competitionId) => InScope(sp =>
        sp.GetRequiredService<CompetitionsDbContext>().ResultsSnapshots.CountAsync(s => s.CompetitionId == competitionId));

    private Task<Dictionary<Guid, StandingRow>> StandingsAsync(Guid seasonId) => InScope(sp =>
        sp.GetRequiredService<LeagueDbContext>().Standings.AsNoTracking().Where(s => s.SeasonId == seasonId).ToDictionaryAsync(s => s.AccountId));
}
