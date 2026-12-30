using System.Net;
using System.Text.Json;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Identity.Auth;
using Ams.Identity.Infrastructure;
using Ams.Wca;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests.Admin;

/// <summary>
/// Panel home pendings (<c>GET /api/admin/pendings</c>): WCA ID conflicts, possible duplicate people, tutored adults without
/// own access; the open deletion requests come with the dashboard. The database is shared by the whole suite, so every
/// test uses its own unique names and looks for its own rows.
/// </summary>
[Collection(ApiTestGroup.Name)]
public class AdminPendingsTests(ApiFixture fixture)
{
    private AuthHost Host => AuthHost.Shared(fixture);

    private static readonly DateOnly ChildBirth = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-9);

    private async Task<ApiClient> AdultAsync(string firstName = "Ana")
    {
        var client = Host.NewClient();
        await client.SignInAsync(await Host.RegisteredEmailAsync(firstName, "García"));
        return client;
    }

    private async Task<ApiClient> BoardAsync()
    {
        var admin = Host.NewClient();
        await AdminTestAuth.SignInAsync(admin);
        return admin;
    }

    private static async Task<Guid> AddChildAsync(ApiClient guardian, string firstName, string lastName, DateOnly birthDate)
    {
        Assert.Equal(HttpStatusCode.NoContent, (await guardian.PutAsync("/api/me/has-children", new { hasChildren = true })).StatusCode);
        var response = await guardian.PostAsync("/api/me/wards", new { firstName, lastName, birthDate });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ApiClient.JsonAsync(response)).GetProperty("accountId").GetGuid();
    }

    private static async Task<JsonElement> PendingsAsync(ApiClient admin)
    {
        var response = await admin.GetAsync("/api/admin/pendings");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ApiClient.JsonAsync(response);
    }

    private static IEnumerable<Guid> Ids(JsonElement people) => people.EnumerateArray().Select(p => p.GetProperty("accountId").GetGuid());

    /// <summary>Letters only (names cannot hold digits).</summary>
    private static string Unique(string prefix) => prefix + string.Concat(Guid.NewGuid().ToByteArray()[..8].Select(b => (char)('a' + (b % 26))));

    [Fact]
    public async Task The_same_child_created_by_two_guardians_is_a_possible_duplicate_until_dismissed()
    {
        using var mother = await AdultAsync();
        using var father = await AdultAsync("Pedro");
        var surname = Unique("Repe");
        var first = await AddChildAsync(mother, "José María", surname, ChildBirth);
        var second = await AddChildAsync(father, "jose  maria", surname.ToUpperInvariant(), ChildBirth); // case, accents, spaces
        var other = await AddChildAsync(father, "José María", surname, ChildBirth.AddDays(1)); // another birth date
        using var admin = await BoardAsync();

        var group = (await PendingsAsync(admin)).GetProperty("possibleDuplicates").EnumerateArray()
            .Single(g => Ids(g.GetProperty("people")).Contains(first));
        Assert.Equal([first, second], Ids(group.GetProperty("people")).Order());
        Assert.DoesNotContain(other, Ids(group.GetProperty("people")));
        Assert.Equal(9, group.GetProperty("age").GetInt32());
        Assert.False(group.GetProperty("people")[0].TryGetProperty("birthDate", out _));

        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync("/api/admin/pendings/duplicates/dismiss", new { accountIds = new[] { first } })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync("/api/admin/pendings/duplicates/dismiss", new { accountIds = new[] { first, second } })).StatusCode);
        Assert.DoesNotContain((await PendingsAsync(admin)).GetProperty("possibleDuplicates").EnumerateArray(), g => Ids(g.GetProperty("people")).Contains(first));
    }

    [Fact]
    public async Task A_tutored_adult_without_own_access_is_listed_with_its_guardians()
    {
        using var guardian = await AdultAsync();
        var guardianId = (await ApiClient.JsonAsync(await guardian.GetAsync("/api/me"))).GetProperty("id").GetGuid();
        var name = Unique("Mayor");
        var ward = await AddChildAsync(guardian, name, "García", ChildBirth);
        using var admin = await BoardAsync();
        Assert.DoesNotContain((await PendingsAsync(admin)).GetProperty("adultWardsWithoutAccess").EnumerateArray(), w => w.GetProperty("person").GetProperty("accountId").GetGuid() == ward);

        await using (var scope = Host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var account = await db.Accounts.FirstAsync(a => a.Id == ward);
            account.BirthDate = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-19);
            await db.SaveChangesAsync();
        }

        var item = (await PendingsAsync(admin)).GetProperty("adultWardsWithoutAccess").EnumerateArray()
            .Single(w => w.GetProperty("person").GetProperty("accountId").GetGuid() == ward);
        Assert.Equal(19, item.GetProperty("age").GetInt32());
        Assert.Equal(guardianId, Assert.Single(Ids(item.GetProperty("guardians"))));
    }

    [Fact]
    public async Task A_wca_id_conflict_is_stored_once_and_leaves_the_list_when_reviewed()
    {
        using var ownerClient = await AdultAsync();
        using var attemptedClient = await AdultAsync("Pedro");
        var owner = (await ApiClient.JsonAsync(await ownerClient.GetAsync("/api/me"))).GetProperty("id").GetGuid();
        var attempted = (await ApiClient.JsonAsync(await attemptedClient.GetAsync("/api/me"))).GetProperty("id").GetGuid();
        var wcaId = "2026" + Unique(string.Empty)[..4].ToUpperInvariant() + Random.Shared.Next(10, 99);
        await using (var scope = Host.Services.CreateAsyncScope())
        {
            var accounts = scope.ServiceProvider.GetRequiredService<WcaAccountService>();
            var person = new WcaPerson(Random.Shared.Next(1_000_000, 9_000_000), wcaId, "Pedro García", "ES");
            await accounts.ReportConflictAsync("link", person, attempted, owner, CancellationToken.None);
            await accounts.ReportConflictAsync("link", person, attempted, owner, CancellationToken.None); // e.g. found again at night
        }

        using var admin = await BoardAsync();
        var conflict = Assert.Single((await PendingsAsync(admin)).GetProperty("wcaConflicts").EnumerateArray(), c => c.GetProperty("wcaId").GetString() == wcaId);
        Assert.Equal("link", conflict.GetProperty("kind").GetString());
        Assert.Equal(owner, conflict.GetProperty("owner").GetProperty("accountId").GetGuid());
        Assert.Equal(attempted, conflict.GetProperty("attempted").GetProperty("accountId").GetGuid());

        var id = conflict.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"/api/admin/pendings/wca-conflicts/{id}/review", new { })).StatusCode);
        Assert.DoesNotContain((await PendingsAsync(admin)).GetProperty("wcaConflicts").EnumerateArray(), c => c.GetProperty("wcaId").GetString() == wcaId);
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync($"/api/admin/pendings/wca-conflicts/{Guid.NewGuid()}/review", new { })).StatusCode);
    }

    [Fact]
    public async Task Open_deletion_requests_are_counted_in_the_dashboard_and_only_the_board_sees_pendings()
    {
        using var admin = await BoardAsync();
        var before = (await ApiClient.JsonAsync(await admin.GetAsync("/api/admin/dashboard"))).GetProperty("pendingDeletionRequests").GetInt32();
        using var person = await AdultAsync();
        Assert.Equal(HttpStatusCode.Accepted, (await person.PostAsync("/api/me/deletion-request", new { reason = "prueba" })).StatusCode);
        var after = (await ApiClient.JsonAsync(await admin.GetAsync("/api/admin/dashboard"))).GetProperty("pendingDeletionRequests").GetInt32();
        Assert.True(after >= before + 1);

        using var anonymous = Host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/admin/pendings")).StatusCode);
    }
}
