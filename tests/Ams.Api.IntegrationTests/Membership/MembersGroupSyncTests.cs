using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Google;
using Ams.Google.Testing;
using Ams.Membership.Billing;
using Ams.Membership.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Ams.Api.IntegrationTests.Membership;

/// <summary>
/// Members' Google Group sync against an in-memory Google. The database is shared by the suite, so each test uses its own
/// group address and only checks its own people.
/// </summary>
[Collection(ApiTestGroup.Name)]
public sealed class MembersGroupSyncTests(ApiFixture fixture)
{
    private AdminMembersHost Host => AdminMembersHost.Shared(fixture);

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string NewGroup() => $"socios-{Guid.NewGuid():N}"[..20] + "@speedcubingmadrid.org";

    private static string Letters() => new([.. Guid.NewGuid().ToString("N")[..8].Select(c => (char)(c is >= '0' and <= '9' ? c + 49 : c))]);

    private async Task<(int Changes, GroupSyncRun Run)> SyncAsync(FakeGoogleGroupMembers google, string group, bool enabled = true)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        var options = Options.Create(new GoogleOptions { SyncGroups = enabled, MembersGroupStaging = group });
        var sync = ActivatorUtilities.CreateInstance<MembersGroupSync>(scope.ServiceProvider, google, options);
        var changes = await sync.RunAsync(CancellationToken.None);
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        var run = await db.GroupSyncRuns.AsNoTracking().Where(r => r.GroupEmail == group).OrderByDescending(r => r.RunAt).FirstOrDefaultAsync();
        return (changes, run!);
    }

    [Fact]
    public async Task Members_and_the_guardians_of_minors_are_added_and_leave_when_the_membership_ends()
    {
        var group = NewGroup();
        var google = new FakeGoogleGroupMembers().Put(group, "Hand.Added@example.test");
        var adult = await Host.NewAccountAsync("Grupo" + Letters(), Today.AddYears(-30));
        await Host.AddPeriodAsync(adult.Id, Now.AddDays(-10), Now.AddDays(300));
        var child = await Host.NewAccountAsync("Grupo" + Letters(), Today.AddYears(-10));
        await Host.AddPeriodAsync(child.Id, Now.AddDays(-10), Now.AddDays(300));
        var guardianEmail = $"tutor{Letters()}@example.test";
        await Host.SetMemberAsync(child.Id, m => m.GuardianEmail = guardianEmail);
        var former = await Host.NewAccountAsync("Grupo" + Letters(), Today.AddYears(-40));
        await Host.AddPeriodAsync(former.Id, Now.AddDays(-400), Now.AddDays(-35), closed: true);

        var (changes, run) = await SyncAsync(google, group);

        var members = google.Of(group);
        Assert.Contains(adult.Email.ToLowerInvariant(), members);
        Assert.Contains(guardianEmail, members);
        Assert.DoesNotContain(child.Email.ToLowerInvariant(), members); // under 14: only the guardians
        Assert.DoesNotContain(former.Email.ToLowerInvariant(), members);
        Assert.Contains("hand.added@example.test", members);
        Assert.True(changes >= 2);
        Assert.Equal((0, null), (run.Failed, run.Error));

        // The adult's membership ends: the next run takes the address out, the hand-added one stays.
        await Host.WithMembership(async db =>
        {
            await db.Periods.Where(p => p.AccountId == adult.Id).ExecuteUpdateAsync(s => s
                .SetProperty(p => p.EndsAt, Now.AddDays(-1))
                .SetProperty(p => p.ClosedAt, Now.AddDays(-1))
                .SetProperty(p => p.EndCause, BillingValues.EndTerminated));
            return 0;
        });

        (_, run) = await SyncAsync(google, group);
        members = google.Of(group);
        Assert.DoesNotContain(adult.Email.ToLowerInvariant(), members);
        Assert.Contains(guardianEmail, members);
        Assert.Contains("hand.added@example.test", members);
        Assert.Equal(1, run.Removed);
    }

    [Fact]
    public async Task A_second_run_changes_nothing_and_a_refused_address_does_not_stop_the_others()
    {
        var group = NewGroup();
        var google = new FakeGoogleGroupMembers();
        var refused = await Host.NewAccountAsync("Grupo" + Letters(), Today.AddYears(-25));
        await Host.AddPeriodAsync(refused.Id, Now.AddDays(-10), Now.AddDays(300));
        google.Refused.Add(refused.Email);

        var (_, first) = await SyncAsync(google, group);
        Assert.Equal("some_addresses_failed", first.Error);
        Assert.True(first.Failed >= 1);
        Assert.True(first.Added > 0);
        Assert.DoesNotContain(refused.Email.ToLowerInvariant(), google.Of(group));

        google.Refused.Clear();
        var (_, second) = await SyncAsync(google, group);
        Assert.Contains(refused.Email.ToLowerInvariant(), google.Of(group));
        Assert.Equal(0, second.Removed);
        var (changes, third) = await SyncAsync(google, group);
        Assert.Equal((0, 0, 0, null), (changes, third.Added, third.Removed, third.Error));
    }

    [Fact]
    public async Task Nothing_happens_when_the_sync_is_off_or_google_is_down()
    {
        var group = NewGroup();
        var google = new FakeGoogleGroupMembers();

        var (changes, run) = await SyncAsync(google, group, enabled: false);
        Assert.Equal(0, changes);
        Assert.Null(run);
        Assert.Empty(google.Of(group));

        google.Fail = true;
        (changes, run) = await SyncAsync(google, group);
        Assert.Equal(0, changes);
        Assert.Equal("google_unavailable", run.Error);
    }
    [Fact]
    public async Task A_test_server_never_touches_the_production_group_and_an_empty_group_does_nothing()
    {
        var google = new FakeGoogleGroupMembers();
        var adult = await Host.NewAccountAsync("Grupo" + Letters(), Today.AddYears(-30));
        await Host.AddPeriodAsync(adult.Id, Now.AddDays(-10), Now.AddDays(300));

        // The test host runs with App:Mode=Staging: even pointed at it by mistake, the production group is refused.
        var (changes, run) = await SyncAsync(google, GoogleOptions.ProductionMembersGroup);
        Assert.Equal(0, changes);
        Assert.Null(run);
        Assert.Empty(google.Of(GoogleOptions.ProductionMembersGroup));

        (changes, _) = await SyncAsync(google, string.Empty);
        Assert.Equal(0, changes);
    }
}
