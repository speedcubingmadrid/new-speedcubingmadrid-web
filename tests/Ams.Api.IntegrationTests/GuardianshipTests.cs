using System.Net;
using System.Text.Json;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Identity.Contracts;
using Ams.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests;

/// <summary>
/// Guardianships (phase 1b): children without own access, acting as a child, more guardians by invitation, removing
/// guardians, own access for the child, and the board's panel actions. Every spec invariant has a test here.
/// </summary>
[Collection(ApiTestGroup.Name)]
public class GuardianshipTests(ApiFixture fixture)
{
    private AuthHost Host => AuthHost.Shared(fixture);

    private static readonly DateOnly ChildBirth = DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-10);

    private async Task<(string Email, ApiClient Client)> GuardianAsync(string firstName = "Ana")
    {
        var email = await Host.RegisteredEmailAsync(firstName, "García");
        var client = Host.NewClient();
        await client.SignInAsync(email);
        return (email, client);
    }

    private static async Task<Guid> AddChildAsync(ApiClient guardian, string firstName = "Lucía")
    {
        var response = await guardian.PostAsync("/api/me/wards", new { firstName, lastName = "García", birthDate = ChildBirth });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await ApiClient.JsonAsync(response)).GetProperty("accountId").GetGuid();
    }

    private static async Task<JsonElement> MeAsync(ApiClient client) => await ApiClient.JsonAsync(await client.GetAsync("/api/me"));

    private static async Task ActAsync(ApiClient client, Guid? accountId)
    {
        var response = await client.PostAsync("/api/me/acting-as", new { accountId });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>Invites <paramref name="email"/> as a guardian of the child and returns the token of the mail.</summary>
    private async Task<string> InviteAsync(ApiClient guardian, Guid child, string email)
    {
        Assert.Equal(HttpStatusCode.NoContent, (await guardian.PostAsync($"/api/me/wards/{child}/guardians", new { email })).StatusCode);
        return CapturingEmailTransport.TokenFrom(await Host.Mail.WaitForAsync(email, m => m.Subject == "Te invitan a ser tutor de una cuenta de AMS"));
    }

    [Fact]
    public async Task A_guardian_adds_a_child_and_manages_it_acting_as_it()
    {
        var (_, guardian) = await GuardianAsync();
        using var _ = guardian;
        var ownId = (await MeAsync(guardian)).GetProperty("id").GetGuid();
        var child = await AddChildAsync(guardian);

        var wards = await ApiClient.JsonAsync(await guardian.GetAsync("/api/me/wards"));
        var ward = Assert.Single(wards.GetProperty("wards").EnumerateArray());
        Assert.Equal(child, ward.GetProperty("accountId").GetGuid());
        Assert.False(ward.GetProperty("hasOwnAccess").GetBoolean());
        Assert.Equal(10, ward.GetProperty("age").GetInt32());

        // Acting as the child: /api/me is the child's, the actor is the guardian, and its data can be edited.
        await ActAsync(guardian, child);
        var me = await MeAsync(guardian);
        Assert.Equal(child, me.GetProperty("id").GetGuid());
        Assert.False(me.GetProperty("hasOwnAccess").GetBoolean());
        Assert.Equal(ownId, me.GetProperty("actor").GetProperty("accountId").GetGuid());
        var edit = await guardian.PutAsync("/api/me/account", new { firstName = "Lucía María", lastName = "García" });
        Assert.Equal(HttpStatusCode.OK, edit.StatusCode);
        Assert.Equal("Lucía María", (await ApiClient.JsonAsync(edit)).GetProperty("firstName").GetString());

        // The own sign-in routes refuse while acting.
        foreach (var url in new[] { "/api/me/sessions", "/api/me/2fa", "/api/me/wca", "/api/me/deletion-request" })
        {
            var refused = await guardian.GetAsync(url);
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
            Assert.Equal("acting_as_ward", (await ApiClient.JsonAsync(refused)).GetProperty("code").GetString());
        }

        // The wards list always belongs to the own account, also while acting; then back to the own account.
        Assert.Single((await ApiClient.JsonAsync(await guardian.GetAsync("/api/me/wards"))).GetProperty("wards").EnumerateArray());
        await ActAsync(guardian, null);
        var back = await MeAsync(guardian);
        Assert.Equal(ownId, back.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, back.GetProperty("actor").ValueKind);
        Assert.Equal(HttpStatusCode.OK, (await guardian.GetAsync("/api/me/sessions")).StatusCode);
    }

    [Fact]
    public async Task The_last_child_used_opens_at_the_next_sign_in()
    {
        var (email, guardian) = await GuardianAsync();
        using var _ = guardian;
        var child = await AddChildAsync(guardian);
        await ActAsync(guardian, child);

        using var later = Host.NewClient();
        await later.SignInAsync(email);
        Assert.Equal(child, (await MeAsync(later)).GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Only_minors_can_be_added_and_only_guardians_can_act()
    {
        var (_, guardian) = await GuardianAsync();
        using var _ = guardian;
        var adult = await guardian.PostAsync("/api/me/wards", new { firstName = "Mayor", lastName = "García", birthDate = ChildBirth.AddYears(-20) });
        Assert.Equal(HttpStatusCode.BadRequest, adult.StatusCode);
        Assert.Equal("ward_adult", (await ApiClient.JsonAsync(adult)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await guardian.PostAsync("/api/me/wards", new { firstName = "", lastName = "García" })).StatusCode);

        var (_, stranger) = await GuardianAsync("Eva");
        using var __ = stranger;
        var child = await AddChildAsync(guardian);
        var refused = await stranger.PostAsync("/api/me/acting-as", new { accountId = child });
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.GetAsync($"/api/me/wards/{child}/guardians")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await stranger.PostAsync($"/api/me/wards/{child}/guardians", new { email = AuthHost.NewEmail() })).StatusCode);
    }

    [Fact]
    public async Task A_second_guardian_accepts_an_invitation_and_the_first_is_told()
    {
        var (firstEmail, first) = await GuardianAsync();
        using var _ = first;
        var child = await AddChildAsync(first);
        var (secondEmail, second) = await GuardianAsync("Pedro");
        using var __ = second;

        var token = await InviteAsync(first, child, secondEmail);
        var again = await first.PostAsync($"/api/me/wards/{child}/guardians", new { email = secondEmail });
        Assert.Equal("invitation_open", (await ApiClient.JsonAsync(again)).GetProperty("code").GetString());
        var list = await ApiClient.JsonAsync(await first.GetAsync($"/api/me/wards/{child}/guardians"));
        Assert.Equal(secondEmail, Assert.Single(list.GetProperty("invitations").EnumerateArray()).GetProperty("email").GetString());

        using var anonymous = Host.NewClient();
        var info = await anonymous.GetAsync("/api/auth/guardian-invitations?token=" + Uri.EscapeDataString(token));
        Assert.Equal("Lucía García", (await ApiClient.JsonAsync(info)).GetProperty("wardName").GetString());

        var accept = await second.PostAsync("/api/me/guardian-invitations/accept", new { token });
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
        Assert.Equal(child, (await ApiClient.JsonAsync(accept)).GetProperty("accountId").GetGuid());
        await Host.Mail.WaitForAsync(firstEmail, m => m.Subject == "Hay un nuevo tutor en la cuenta de Lucía García" && m.TextBody.Contains("Pedro García", StringComparison.Ordinal));

        var guardians = await ApiClient.JsonAsync(await second.GetAsync($"/api/me/wards/{child}/guardians"));
        Assert.Equal(2, guardians.GetProperty("guardians").GetArrayLength());
        Assert.Equal(0, guardians.GetProperty("invitations").GetArrayLength());
        await ActAsync(second, child);
        Assert.Equal(child, (await MeAsync(second)).GetProperty("id").GetGuid());

        // The token is single use.
        Assert.Equal(HttpStatusCode.BadRequest, (await second.PostAsync("/api/me/guardian-invitations/accept", new { token })).StatusCode);
    }

    [Fact]
    public async Task An_invitation_can_be_cancelled()
    {
        var (_, guardian) = await GuardianAsync();
        using var _ = guardian;
        var child = await AddChildAsync(guardian);
        var invitee = AuthHost.NewEmail();
        var token = await InviteAsync(guardian, child, invitee);
        var id = (await ApiClient.JsonAsync(await guardian.GetAsync($"/api/me/wards/{child}/guardians"))).GetProperty("invitations")[0].GetProperty("id").GetGuid();

        Assert.Equal(HttpStatusCode.NoContent, (await guardian.DeleteAsync($"/api/me/wards/{child}/invitations/{id}")).StatusCode);
        var (_, other) = await GuardianAsync("Eva");
        using var __ = other;
        Assert.Equal(HttpStatusCode.BadRequest, (await other.PostAsync("/api/me/guardian-invitations/accept", new { token })).StatusCode);
    }

    [Fact]
    public async Task The_last_guardian_of_a_minor_without_access_stays_and_a_removed_guardian_stops_acting_at_once()
    {
        var (_, first) = await GuardianAsync();
        using var _ = first;
        var firstId = (await MeAsync(first)).GetProperty("id").GetGuid();
        var child = await AddChildAsync(first);

        var alone = await first.DeleteAsync($"/api/me/wards/{child}/guardians/{firstId}");
        Assert.Equal(HttpStatusCode.Conflict, alone.StatusCode);
        Assert.Equal("last_guardian", (await ApiClient.JsonAsync(alone)).GetProperty("code").GetString());

        var (secondEmail, second) = await GuardianAsync("Pedro");
        using var __ = second;
        var secondId = (await MeAsync(second)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await second.PostAsync("/api/me/guardian-invitations/accept", new { token = await InviteAsync(first, child, secondEmail) })).StatusCode);
        await ActAsync(second, child);

        Assert.Equal(HttpStatusCode.NoContent, (await first.DeleteAsync($"/api/me/wards/{child}/guardians/{secondId}")).StatusCode);
        await Host.Mail.WaitForAsync(secondEmail, m => m.Subject == "Ya no eres tutor de la cuenta de Lucía García");
        var me = await MeAsync(second);
        Assert.Equal(secondId, me.GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, me.GetProperty("actor").ValueKind);
        Assert.Empty((await ApiClient.JsonAsync(await second.GetAsync("/api/me/wards"))).GetProperty("wards").EnumerateArray());
    }

    [Fact]
    public async Task A_child_gets_its_own_access_and_never_sees_its_guardians_accounts()
    {
        var (_, guardian) = await GuardianAsync();
        using var _ = guardian;
        var guardianId = (await MeAsync(guardian)).GetProperty("id").GetGuid();
        var child = await AddChildAsync(guardian);
        var childEmail = AuthHost.NewEmail();

        Assert.Equal(HttpStatusCode.NoContent, (await guardian.PostAsync($"/api/me/wards/{child}/access", new { email = childEmail })).StatusCode);
        var token = CapturingEmailTransport.TokenFrom(await Host.Mail.WaitForAsync(childEmail, m => m.Subject == "Crea tu contraseña de AMS"));
        Assert.Equal(childEmail, (await ApiClient.JsonAsync(await guardian.GetAsync($"/api/me/wards/{child}/guardians"))).GetProperty("ownAccessEmail").GetString());

        using var kid = Host.NewClient();
        await kid.RefreshCsrfAsync();
        Assert.Equal(childEmail, (await ApiClient.JsonAsync(await kid.GetAsync("/api/auth/ward-access?token=" + Uri.EscapeDataString(token)))).GetProperty("email").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await kid.PostAsync("/api/auth/ward-access", new { token, password = "short" })).StatusCode);
        var created = await kid.PostAsync("/api/auth/ward-access", new { token, password = "una contraseña larga del niño" });
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        Assert.True((await ApiClient.JsonAsync(created)).GetProperty("hasOwnAccess").GetBoolean());

        using var signedIn = Host.NewClient();
        await signedIn.SignInAsync(childEmail, "una contraseña larga del niño");
        Assert.Equal(child, (await MeAsync(signedIn)).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Forbidden, (await signedIn.PostAsync("/api/me/acting-as", new { accountId = guardianId })).StatusCode);
        Assert.Empty((await ApiClient.JsonAsync(await signedIn.GetAsync("/api/me/wards"))).GetProperty("wards").EnumerateArray());

        // The guardianship stays, and a child with own access can be left by its only guardian.
        Assert.True(Assert.Single((await ApiClient.JsonAsync(await guardian.GetAsync("/api/me/wards"))).GetProperty("wards").EnumerateArray()).GetProperty("hasOwnAccess").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await guardian.PostAsync($"/api/me/wards/{child}/access", new { email = AuthHost.NewEmail() })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await guardian.DeleteAsync($"/api/me/wards/{child}/guardians/{guardianId}")).StatusCode);
    }

    [Fact]
    public async Task Tengo_hijos_shows_the_section_and_cannot_be_cleared_while_tutoring()
    {
        static async Task<bool> SessionHasWards(ApiClient client) =>
            (await ApiClient.JsonAsync(await client.GetAsync("/api/auth/session"))).GetProperty("hasWards").GetBoolean();

        var (_, adult) = await GuardianAsync();
        using var _ = adult;
        Assert.False((await MeAsync(adult)).GetProperty("hasChildren").GetBoolean());
        Assert.False(await SessionHasWards(adult));

        Assert.Equal(HttpStatusCode.NoContent, (await adult.PutAsync("/api/me/has-children", new { hasChildren = true })).StatusCode);
        Assert.True((await MeAsync(adult)).GetProperty("hasChildren").GetBoolean());
        Assert.True(await SessionHasWards(adult));
        Assert.Equal(HttpStatusCode.NoContent, (await adult.PutAsync("/api/me/has-children", new { hasChildren = false })).StatusCode);
        Assert.False((await MeAsync(adult)).GetProperty("hasChildren").GetBoolean());

        // Adding a child ticks it, and it cannot be cleared while the person tutors someone; the child sees its guardians.
        var child = await AddChildAsync(adult);
        Assert.True((await MeAsync(adult)).GetProperty("hasChildren").GetBoolean());
        var refused = await adult.PutAsync("/api/me/has-children", new { hasChildren = false });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("has_wards", (await ApiClient.JsonAsync(refused)).GetProperty("code").GetString());

        await ActAsync(adult, child);
        var me = await MeAsync(adult);
        Assert.False(me.GetProperty("hasChildren").GetBoolean());
        Assert.True(me.GetProperty("hasGuardians").GetBoolean());
        Assert.Equal(HttpStatusCode.Conflict, (await adult.PutAsync("/api/me/has-children", new { hasChildren = true })).StatusCode);
    }

    [Fact]
    public async Task A_minor_cannot_tick_tengo_hijos()
    {
        var (_, guardian) = await GuardianAsync();
        using var _ = guardian;
        var child = await AddChildAsync(guardian);
        var childEmail = AuthHost.NewEmail();
        Assert.Equal(HttpStatusCode.NoContent, (await guardian.PostAsync($"/api/me/wards/{child}/access", new { email = childEmail })).StatusCode);
        var token = CapturingEmailTransport.TokenFrom(await Host.Mail.WaitForAsync(childEmail, m => m.Subject == "Crea tu contraseña de AMS"));
        using var kid = Host.NewClient();
        await kid.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.OK, (await kid.PostAsync("/api/auth/ward-access", new { token, password = "una contraseña larga del niño" })).StatusCode);

        using var signedIn = Host.NewClient();
        await signedIn.SignInAsync(childEmail, "una contraseña larga del niño");
        var refused = await signedIn.PutAsync("/api/me/has-children", new { hasChildren = true });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("guardian_minor", (await ApiClient.JsonAsync(refused)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_board_lists_adds_and_ends_guardianships_with_a_reason()
    {
        var (_, guardian) = await GuardianAsync();
        using var _ = guardian;
        var child = await AddChildAsync(guardian);
        var (otherEmail, other) = await GuardianAsync("Pedro");
        using var __ = other;
        var otherMe = await MeAsync(other);
        using var admin = Host.NewClient();
        await Admin.AdminTestAuth.SignInAsync(admin);
        var url = $"/api/admin/people/{child}/guardianships";

        Assert.Single((await ApiClient.JsonAsync(await admin.GetAsync(url))).GetProperty("guardians").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await admin.PostAsync(url, new { guardianUsername = otherMe.GetProperty("username").GetString() })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync(url, new { guardianUsername = otherMe.GetProperty("username").GetString(), reason = "Padre, comprobado en persona" })).StatusCode);
        Assert.Equal(child, Assert.Single((await ApiClient.JsonAsync(await other.GetAsync("/api/me/wards"))).GetProperty("wards").EnumerateArray()).GetProperty("accountId").GetGuid());

        // A cycle is refused (the child cannot tutor its guardian), and an unknown user name is a 404.
        var childUsername = Assert.Single((await ApiClient.JsonAsync(await other.GetAsync("/api/me/wards"))).GetProperty("wards").EnumerateArray()).GetProperty("username").GetString();
        var cycle = await admin.PostAsync($"/api/admin/people/{otherMe.GetProperty("id").GetGuid()}/guardianships", new { guardianUsername = childUsername, reason = "prueba" });
        Assert.Equal(HttpStatusCode.Conflict, cycle.StatusCode);
        Assert.Equal("guardianship_cycle", (await ApiClient.JsonAsync(cycle)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await admin.PostAsync(url, new { guardianUsername = "nadie.existe", reason = "prueba" })).StatusCode);

        var listed = await ApiClient.JsonAsync(await admin.GetAsync(url));
        var row = listed.GetProperty("guardians").EnumerateArray().First(g => g.GetProperty("accountId").GetGuid() == otherMe.GetProperty("id").GetGuid());
        Assert.True(row.GetProperty("addedByBoard").GetBoolean());
        Assert.Equal(HttpStatusCode.NoContent, (await admin.PostAsync($"{url}/{row.GetProperty("guardianshipId").GetGuid()}/end", new { reason = "Ya no es tutor legal" })).StatusCode);
        await Host.Mail.WaitForAsync(otherEmail, m => m.Subject == "Ya no eres tutor de la cuenta de Lucía García" && m.TextBody.Contains("La junta", StringComparison.Ordinal));
        Assert.Empty((await ApiClient.JsonAsync(await other.GetAsync("/api/me/wards"))).GetProperty("wards").EnumerateArray());
    }

    private async Task SetBirthDateAsync(Guid accountId, DateOnly birthDate)
    {
        await using var scope = Host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var account = await db.Accounts.FirstAsync(a => a.Id == accountId);
        account.BirthDate = birthDate;
        await db.SaveChangesAsync();
    }

    private async Task<int> RunAdultNoticeAsync()
    {
        await using var scope = Host.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IIdentityJobs>().NotifyAdultWardsAsync(CancellationToken.None);
    }

    [Fact]
    public async Task At_18_the_ward_and_its_guardians_are_told_and_the_ward_ends_the_guardianships()
    {
        var (guardianEmail, guardian) = await GuardianAsync();
        using var _ = guardian;
        var child = await AddChildAsync(guardian, "Marta");
        var childEmail = AuthHost.NewEmail();
        Assert.Equal(HttpStatusCode.NoContent, (await guardian.PostAsync($"/api/me/wards/{child}/access", new { email = childEmail })).StatusCode);
        var token = CapturingEmailTransport.TokenFrom(await Host.Mail.WaitForAsync(childEmail, m => m.Subject == "Crea tu contraseña de AMS"));
        using var kid = Host.NewClient();
        await kid.RefreshCsrfAsync();
        Assert.Equal(HttpStatusCode.OK, (await kid.PostAsync("/api/auth/ward-access", new { token, password = "una contraseña larga de Marta" })).StatusCode);
        using var signedIn = Host.NewClient();
        await signedIn.SignInAsync(childEmail, "una contraseña larga de Marta");

        // A minor cannot end its guardianships.
        Assert.False((await ApiClient.JsonAsync(await signedIn.GetAsync("/api/me/wards"))).GetProperty("canEndGuardianships").GetBoolean());
        var early = await signedIn.PostAsync("/api/me/guardians/end");
        Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
        Assert.Equal("not_adult", (await ApiClient.JsonAsync(early)).GetProperty("code").GetString());

        // Turned 18 two days ago: the daily job tells the person and the guardian, once.
        await SetBirthDateAsync(child, DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-18).AddDays(-2));
        Assert.True(await RunAdultNoticeAsync() >= 1);
        await RunAdultNoticeAsync();
        await Host.Mail.WaitForAsync(childEmail, m => m.Subject == "Ya eres mayor de edad: tu cuenta de la AMS" && m.TextBody.Contains("Terminar las tutelas", StringComparison.Ordinal));
        await Host.Mail.WaitForAsync(guardianEmail, m => m.Subject == "Marta ya es mayor de edad");
        Assert.Equal(1, Host.Mail.To(guardianEmail).Count(m => m.Subject == "Marta ya es mayor de edad"));

        // The adult confirms: the guardianships end, the guardian is told and can no longer act on the account.
        Assert.True((await ApiClient.JsonAsync(await signedIn.GetAsync("/api/me/wards"))).GetProperty("canEndGuardianships").GetBoolean());
        await ActAsync(guardian, child);
        Assert.Equal(HttpStatusCode.NoContent, (await signedIn.PostAsync("/api/me/guardians/end")).StatusCode);
        await Host.Mail.WaitForAsync(guardianEmail, m => m.Subject == "Ya no eres tutor de la cuenta de Marta García" && m.TextBody.Contains("mayor de edad", StringComparison.Ordinal));
        Assert.Equal(JsonValueKind.Null, (await MeAsync(guardian)).GetProperty("actor").ValueKind);
        Assert.Empty((await ApiClient.JsonAsync(await guardian.GetAsync("/api/me/wards"))).GetProperty("wards").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await signedIn.PostAsync("/api/me/guardians/end")).StatusCode);
    }

    [Fact]
    public async Task An_adult_ward_without_own_access_keeps_its_last_guardian()
    {
        var (_, guardian) = await GuardianAsync();
        using var _ = guardian;
        var guardianId = (await MeAsync(guardian)).GetProperty("id").GetGuid();
        var child = await AddChildAsync(guardian);
        await SetBirthDateAsync(child, DateOnly.FromDateTime(DateTime.UtcNow).AddYears(-19));

        var refused = await guardian.DeleteAsync($"/api/me/wards/{child}/guardians/{guardianId}");
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("last_guardian", (await ApiClient.JsonAsync(refused)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_minors_notices_go_to_every_guardian_with_an_account()
    {
        var (firstEmail, first) = await GuardianAsync();
        using var _ = first;
        var child = await AddChildAsync(first);
        var (secondEmail, second) = await GuardianAsync("Pedro");
        using var __ = second;
        Assert.Equal(HttpStatusCode.OK, (await second.PostAsync("/api/me/guardian-invitations/accept", new { token = await InviteAsync(first, child, secondEmail) })).StatusCode);

        await using var scope = Host.Services.CreateAsyncScope();
        var info = await scope.ServiceProvider.GetRequiredService<IIdentityApi>().GetMailInfoAsync(child);
        Assert.NotNull(info);
        Assert.False(info.HasOwnAccess);
        Assert.Equal(new[] { firstEmail, secondEmail }.Order(StringComparer.Ordinal), info.GuardianEmails!.Order(StringComparer.Ordinal));
    }
}
