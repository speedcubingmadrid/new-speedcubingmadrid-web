using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Competitions.Application;
using Ams.Competitions.Contracts;
using Ams.Competitions.Domain;
using Ams.Competitions.Infrastructure;
using Ams.SharedKernel.Outbox;
using Ams.Wca;
using Ams.Wca.Testing;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Ams.Api.IntegrationTests;

/// <summary>Competitions sync + public endpoint against a real PostgreSQL, with <see cref="FakeWcaClient"/> instead of the WCA.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class CompetitionsTests : IAsyncLifetime
{
    private static readonly DateOnly Today = MadridClock.Today(TimeProvider.System);
    private readonly WebApplicationFactory<Program> _factory;
    private FakeWcaClient _wca = new();

    public CompetitionsTests(ApiFixture fixture)
    {
        _factory = fixture.Factory.WithWebHostBuilder(builder => builder.ConfigureServices(services =>
        {
            services.RemoveOutboxDispatcher();
            services.RemoveAll<IWcaClient>();
            services.AddSingleton<IWcaClient>(_ => new CurrentWca(() => _wca));
        }));
    }

    /// <summary>Forwards to whichever fake the test is using right now (the fake itself cannot drop competitions).</summary>
    private sealed class CurrentWca(Func<FakeWcaClient> current) : IWcaClient
    {
        public Task<IReadOnlyList<WcaCompetition>> GetUpcomingCompetitionsAsync(
            string countryIso2, DateOnly start, bool includeCancelled, CancellationToken cancellationToken) =>
            current().GetUpcomingCompetitionsAsync(countryIso2, start, includeCancelled, cancellationToken);

        public Task<WcaCompetition?> GetCompetitionAsync(string id, CancellationToken cancellationToken) =>
            current().GetCompetitionAsync(id, cancellationToken);

        public Task<string?> GetUserWcaIdAsync(int userId, CancellationToken cancellationToken) =>
            current().GetUserWcaIdAsync(userId, cancellationToken);

        public Task<IReadOnlyList<WcaResult>> GetCompetitionResultsAsync(string competitionId, CancellationToken cancellationToken) =>
            current().GetCompetitionResultsAsync(competitionId, cancellationToken);

        public Task<WcaPersonRanks?> GetPersonRanksAsync(string wcaId, CancellationToken cancellationToken) =>
            current().GetPersonRanksAsync(wcaId, cancellationToken);
    }

    public async Task InitializeAsync()
    {
        _ = _factory.Server;
        await using var scope = _factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<CompetitionsDbContext>();
        await db.Database.ExecuteSqlRawAsync("TRUNCATE competitions.competitions; DELETE FROM competitions.outbox_messages");
        scope.ServiceProvider.GetRequiredService<UpcomingCompetitionsCache>().Invalidate();
    }

    public async Task DisposeAsync() => await _factory.DisposeAsync();

    private static WcaCompetition Wca(
        string id, string city, int startInDays, int lengthDays = 1, string country = "ES", DateTimeOffset? cancelledAt = null)
    {
        using var doc = JsonDocument.Parse($$"""{"id":"{{id}}","city":"{{city}}"}""");
        return new WcaCompetition(
            id, $"Name of {id}", city, country,
            Today.AddDays(startInDays), Today.AddDays(startInDays + lengthDays - 1),
            DateTimeOffset.UtcNow.AddDays(-5), cancelledAt, $"https://www.worldcubeassociation.org/competitions/{id}",
            null, doc.RootElement.Clone());
    }

    private async Task<CompetitionSyncResult> SyncAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<CompetitionSyncService>().RunAsync(CancellationToken.None);
    }

    private async Task<T> WithDbAsync<T>(Func<CompetitionsDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<CompetitionsDbContext>());
    }

    private Task<List<CompetitionAnnounced>> AnnouncedAsync() => WithDbAsync(async db =>
    {
        var messages = await db.Set<OutboxMessage>().AsNoTracking().ToListAsync();
        return messages
            .Where(m => m.Type.StartsWith(typeof(CompetitionAnnounced).FullName!, StringComparison.Ordinal))
            .Select(m => JsonSerializer.Deserialize<CompetitionAnnounced>(m.Payload)!)
            .ToList();
    });

    private async Task<UpcomingCompetitionsResponse> GetUpcomingAsync(string? scope)
    {
        using var client = _factory.CreateClient();
        var response = await client.GetAsync(scope is null ? "/api/competitions/upcoming" : $"/api/competitions/upcoming?scope={scope}");
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<UpcomingCompetitionsResponse>())!;
    }

    [Fact]
    public async Task Sync_is_idempotent_and_updates_rows_in_place()
    {
        _wca.Add(Wca("A2027", "Madrid", 10), Wca("B2027", "Sevilla", 20));

        var first = await SyncAsync();
        var seen = await WithDbAsync(db => db.Competitions.AsNoTracking().ToDictionaryAsync(c => c.Id));
        var second = await SyncAsync();
        var after = await WithDbAsync(db => db.Competitions.AsNoTracking().ToDictionaryAsync(c => c.Id));

        Assert.Equal(2, first.Added);
        Assert.Equal(0, second.Added);
        Assert.Equal(2, second.Updated);
        Assert.Equal(2, after.Count);
        Assert.All(after, kv => Assert.Equal(seen[kv.Key].FirstSeenAt, kv.Value.FirstSeenAt));
        Assert.All(after, kv => Assert.True(kv.Value.LastSyncedAt >= seen[kv.Key].LastSyncedAt));
        Assert.DoesNotContain("email", after["A2027"].Raw, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Changed_data_is_applied_to_the_same_row()
    {
        _wca.Add(Wca("A2027", "Madrid", 10));
        await SyncAsync();
        _wca = new FakeWcaClient().Add(Wca("A2027", "Madrid", 15) with { Name = "Renamed" });
        await SyncAsync();

        var row = await WithDbAsync(db => db.Competitions.AsNoTracking().SingleAsync());
        Assert.Equal("Renamed", row.Name);
        Assert.Equal(Today.AddDays(15), row.StartDate);
        Assert.Empty((await AnnouncedAsync()).Skip(1));
    }

    [Fact]
    public async Task Madrid_flag_follows_the_detector()
    {
        _wca.Add(
            Wca("Town2027", "El Vellón, Madrid", 10),
            Wca("City2027", "Madrid", 11),
            Wca("Toledo2027", "Madridejos, Toledo", 12),
            Wca("Barna2027", "Barcelona", 13));

        await SyncAsync();

        var flags = await WithDbAsync(db => db.Competitions.AsNoTracking().ToDictionaryAsync(c => c.Id, c => c.IsMadrid));
        Assert.True(flags["Town2027"]);
        Assert.True(flags["City2027"]);
        Assert.False(flags["Toledo2027"]);
        Assert.False(flags["Barna2027"]);
    }

    [Fact]
    public async Task Cancelled_competitions_keep_their_row_but_leave_the_listings()
    {
        _wca.Add(Wca("Keep2027", "Madrid", 10), Wca("Drop2027", "Madrid", 11));
        await SyncAsync();
        Assert.Equal(2, (await GetUpcomingAsync("madrid")).Competitions.Count);

        _wca = new FakeWcaClient().Add(
            Wca("Keep2027", "Madrid", 10),
            Wca("Drop2027", "Madrid", 11, cancelledAt: DateTimeOffset.UtcNow));
        var result = await SyncAsync();
        Assert.Equal(1, result.NewlyCancelled);

        var rows = await WithDbAsync(db => db.Competitions.AsNoTracking().ToListAsync());
        Assert.Equal(2, rows.Count);
        Assert.NotNull(rows.Single(c => c.Id == "Drop2027").CancelledAt);
        Assert.Equal(["Keep2027"], (await GetUpcomingAsync("madrid")).Competitions.Select(c => c.Id));
        Assert.Equal(["Keep2027"], (await GetUpcomingAsync("spain")).Competitions.Select(c => c.Id));
    }

    [Fact]
    public async Task Announced_event_is_emitted_once_per_new_competition()
    {
        _wca.Add(
            Wca("New2027", "Madrid", 10),
            Wca("Cancelled2027", "Madrid", 11, cancelledAt: DateTimeOffset.UtcNow));
        _wca.Add(Wca("Skipped2027", "Madrid", 12, cancelledAt: DateTimeOffset.UtcNow)); // cancelled and never announced

        await SyncAsync();
        await SyncAsync();
        _wca.Add(Wca("Later2027", "Barcelona", 30));
        await SyncAsync();

        var events = await AnnouncedAsync();
        Assert.Equal(["Later2027", "New2027"], events.Select(e => e.WcaId).Order());
        var announced = events.Single(e => e.WcaId == "New2027");
        Assert.True(announced.IsMadrid);
        Assert.Equal(Today.AddDays(10), announced.StartDate);
        Assert.Equal("https://www.worldcubeassociation.org/competitions/New2027", announced.Url);
    }

    [Fact]
    public async Task Failing_wca_leaves_the_data_untouched()
    {
        _wca.Add(Wca("A2027", "Madrid", 10));
        await SyncAsync();
        _wca.FailWith = new HttpRequestException("wca down");

        await Assert.ThrowsAsync<HttpRequestException>(SyncAsync);

        Assert.Single(await WithDbAsync(db => db.Competitions.AsNoTracking().ToListAsync()));
    }

    [Fact]
    public async Task Upcoming_endpoint_filters_by_scope_hides_past_and_orders_by_start_date()
    {
        _wca.Add(
            Wca("Late2027", "Madrid", 40),
            Wca("Soon2027", "Alcalá de Henares, Madrid", 5),
            Wca("Elsewhere2027", "Valencia", 10),
            Wca("Ongoing2027", "Madrid", 0, lengthDays: 3));
        await SyncAsync();
        await WithDbAsync(async db =>
        {
            // A finished competition (the sync never fetches those, but old rows stay in the table).
            db.Competitions.Add(Competition.CreateFrom(Wca("Past2027", "Madrid", -20), isMadrid: true, DateTimeOffset.UtcNow));
            await db.SaveChangesAsync();
            return 0;
        });

        var madrid = await GetUpcomingAsync("madrid");
        var spain = await GetUpcomingAsync("spain");
        var defaulted = await GetUpcomingAsync(null);

        Assert.Equal("madrid", madrid.Scope);
        Assert.Equal(["Ongoing2027", "Soon2027", "Late2027"], madrid.Competitions.Select(c => c.Id));
        Assert.Equal(["Ongoing2027", "Soon2027", "Elsewhere2027", "Late2027"], spain.Competitions.Select(c => c.Id));
        Assert.Equal("spain", spain.Scope);
        Assert.Equal(madrid.Competitions.Select(c => c.Id), defaulted.Competitions.Select(c => c.Id));
        Assert.NotNull(spain.LastSyncedAt);
        Assert.True(spain.Competitions.Single(c => c.Id == "Soon2027").IsMadrid);
        Assert.Equal("https://www.worldcubeassociation.org/competitions/Soon2027", madrid.Competitions[1].Url);
    }

    [Fact]
    public async Task Upcoming_endpoint_rejects_an_unknown_scope_and_serves_empty_lists()
    {
        using var client = _factory.CreateClient();

        var bad = await client.GetAsync("/api/competitions/upcoming?scope=europe");
        var empty = await GetUpcomingAsync("madrid");

        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Empty(empty.Competitions);
        Assert.Null(empty.LastSyncedAt);
    }

    [Fact]
    public async Task Upcoming_response_is_cached_until_the_next_sync()
    {
        _wca.Add(Wca("A2027", "Madrid", 10));
        await SyncAsync();
        Assert.Single((await GetUpcomingAsync("madrid")).Competitions);

        await WithDbAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM competitions.competitions"));
        Assert.Single((await GetUpcomingAsync("madrid")).Competitions); // still served from the 5 minute cache

        await SyncAsync(); // a sync empties the cache
        Assert.Single((await GetUpcomingAsync("madrid")).Competitions);
        await WithDbAsync(db => db.Database.ExecuteSqlRawAsync("DELETE FROM competitions.competitions"));
        await using var scope = _factory.Services.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<UpcomingCompetitionsCache>().Invalidate();
        Assert.Empty((await GetUpcomingAsync("madrid")).Competitions);
    }
}
