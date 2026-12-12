using System.Net;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Identity.Contracts;
using Ams.Identity.Infrastructure;
using Ams.Membership.Infrastructure;
using Ams.Membership.Privacy;
using Ams.SharedKernel.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests.Privacy;

/// <summary>M5 right to erasure: <c>POST /api/admin/privacy/accounts/{id}/erase</c> and the cross-module <see cref="AccountErasureService"/>.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class ErasureTests(ApiFixture fixture)
{
    private PrivacyHost Host => PrivacyHost.Default(fixture);

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Tag() => new([.. Guid.NewGuid().ToString("N")[..8].Select(c => (char)(c is >= (char)48 and <= (char)57 ? c + 49 : c))]);

    private sealed record Seeded(ApiClient Client, ApiClient SecondSession, Guid Id, string Email, string Username, string Tag, Guid QueuedMail, Guid SentMail, string CustomerId);

    /// <summary>A former member (nothing active) with data in every module, two open sessions and a deletion request.</summary>
    private async Task<Seeded> SeedAsync()
    {
        var tag = Tag();
        var (client, id, email) = await Host.SignedInUserAsync("Beatriz", "Olvido" + tag);
        var second = Host.NewClient();
        await second.SignInAsync(email);

        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/me/profile", new { nif = "12345678Z", phone = "600123456", birthDate = PrivacyHost.Iso(Today.AddYears(-15)) })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/me/guardian-data", new { fullName = "Tutor Olvido " + tag, nif = "12345678Z", email = "tutor@example.test", phone = "600123456" })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync("/api/me/consents", new { consents = new[] { new { type = "data_processing", granted = true, textVersion = "v1" } } })).StatusCode);
        var customer = "cus_erase_" + tag;
        await Host.SetMemberAsync(id, m => m.StripeCustomerId = customer);
        await Host.AddPeriodAsync(id, DateTimeOffset.UtcNow.AddDays(-500), DateTimeOffset.UtcNow.AddDays(-135));
        await Host.AddPaymentAsync(id, DateTimeOffset.UtcNow.AddDays(-500), "Pagador " + tag, "87654321X");
        var queued = await Host.AddMailLogAsync(id, "queued", DateTimeOffset.UtcNow.AddMinutes(-1), "erase-queued@example.test");
        var sent = await Host.AddMailLogAsync(id, "sent", DateTimeOffset.UtcNow.AddDays(-10), "erase-sent@example.test", "Asunto " + tag);
        var ownEvent = "evt_erase_" + tag;
        var otherEvent = "evt_other_" + tag;
        var ownPayload = "{\"customer\":\"" + customer + "\",\"customer_name\":\"Pagador " + tag + "\"}";
        var otherPayload = "{\"customer\":\"cus_someone_else\"}";
        await Host.WithMembership(db => db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO membership.stripe_events (id, type, payload, received_at) VALUES ({ownEvent}, 'invoice.paid', {ownPayload}::jsonb, now()), ({otherEvent}, 'invoice.paid', {otherPayload}::jsonb, now())"));
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/me/deletion-request", new { reason = "Me voy" })).StatusCode);

        var username = await Host.WithIdentity(db => db.Accounts.AsNoTracking().Where(a => a.Id == id).Select(a => a.Username).SingleAsync());
        return new Seeded(client, second, id, email, username, tag, queued, sent, customer);
    }

    private static object Confirm(string username, string reason = "Solicitud de la persona") => new { confirm = username, reason };

    [Fact]
    public async Task Erasure_deletes_everything_but_an_encrypted_legal_record_and_the_audit_log()
    {
        var s = await SeedAsync();
        using var member = s.Client;
        using var second = s.SecondSession;
        var auditBefore = (await Host.AuditActionsAsync(s.Id.ToString())).Count;
        await Host.WithIdentity(async db =>
        {
            db.RecoveryCodes.Add(new RecoveryCode { Id = Guid.CreateVersion7(), AccountId = s.Id, CodeHash = new string('a', 64), CreatedAt = DateTimeOffset.UtcNow });
            await db.SaveChangesAsync();
            return 0;
        });
        using var board = await Host.AdminAsync(accountId: Guid.NewGuid());

        var response = await board.PostAsync($"/api/admin/privacy/accounts/{s.Id}/erase", Confirm(s.Username));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ApiClient.JsonAsync(response);
        Assert.True(body.GetProperty("erased").GetBoolean());
        Assert.Equal(1, body.GetProperty("paymentsDeleted").GetInt32());
        Assert.True(body.GetProperty("legalRecordKept").GetBoolean());

        // Identity: anonymised, credentials and sessions gone, both open sessions stop working at once.
        Assert.Equal(HttpStatusCode.Unauthorized, (await member.GetAsync("/api/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await second.GetAsync("/api/me")).StatusCode);
        var account = await Host.WithIdentity(db => db.Accounts.AsNoTracking().SingleAsync(a => a.Id == s.Id));
        Assert.StartsWith("erased.", account.Username, StringComparison.Ordinal);
        Assert.Equal("Cuenta", account.FirstName);
        Assert.Equal("eliminada", account.LastName);
        Assert.Null(account.BirthDate);
        Assert.Null(account.ContactEmail);
        Assert.Null(account.WcaId);
        Assert.NotNull(account.DeletedAt);
        Assert.Equal(0, await Host.WithIdentity(db => db.Sessions.CountAsync(x => x.AccountId == s.Id)));
        Assert.Equal(0, await Host.WithIdentity(db => db.Credentials.CountAsync(x => x.AccountId == s.Id)));
        Assert.Equal(0, await Host.WithIdentity(db => db.EmailTokens.CountAsync(x => x.AccountId == s.Id)));
        Assert.Equal(0, await Host.WithIdentity(db => db.RecoveryCodes.CountAsync(x => x.AccountId == s.Id)));
        Assert.Equal(0, await Host.WithIdentity(db => db.KnownDevices.CountAsync(x => x.AccountId == s.Id)));
        using (var anonymous = Host.NewClient())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.LoginAsync(s.Email, AuthHost.Password)).StatusCode);
        }

        // Membership: everything of the account is gone (board decision 2026-12-12).
        Assert.False(await Host.WithMembership(db => db.Members.AnyAsync(m => m.AccountId == s.Id)));
        Assert.False(await Host.WithMembership(db => db.Payments.AnyAsync(p => p.AccountId == s.Id)));
        Assert.False(await Host.WithMembership(db => db.Consents.AnyAsync(c => c.AccountId == s.Id)));
        Assert.False(await Host.WithMembership(db => db.Periods.AnyAsync(p => p.AccountId == s.Id)));
        Assert.False(await Host.WithMembership(db => db.DeletionRequests.AnyAsync(r => r.AccountId == s.Id)));

        // Messaging: the log rows are gone, so the queued mail is never sent.
        Assert.False(await Host.WithScoped(sp => sp.GetRequiredService<Ams.Messaging.Infrastructure.MessagingDbContext>()
            .EmailLog.AnyAsync(e => e.AccountId == s.Id)));

        // What the law requires is kept only as an encrypted legal record, for 6 years after the last fact.
        var legal = await Host.WithScoped(sp => sp.GetRequiredService<Ams.Audit.Infrastructure.AuditDbContext>()
            .LegalRecords.AsNoTracking().SingleAsync(r => r.EntityId == s.Id.ToString()));
        Assert.Equal(AccountErasureService.LegalRecordKind, legal.Kind);
        Assert.Contains("Pagador " + s.Tag, legal.Payload, StringComparison.Ordinal);
        Assert.Contains("87654321X", legal.Payload, StringComparison.Ordinal);
        Assert.Contains("data_processing", legal.Payload, StringComparison.Ordinal);
        Assert.True(legal.KeepUntil > DateTimeOffset.UtcNow.AddYears(5));
        var raw = await Host.WithScoped(sp => sp.GetRequiredService<Ams.Audit.Infrastructure.AuditDbContext>().Database
            .SqlQuery<string>($"SELECT payload AS \"Value\" FROM audit.legal_records WHERE entity_id = {s.Id.ToString()}").SingleAsync());
        Assert.DoesNotContain(s.Tag, raw, StringComparison.Ordinal);

        // Raw Stripe webhook bodies of this customer are blanked, other people's are not.
        var payloads = await Host.WithMembership(db => db.Database
            .SqlQuery<string>($"SELECT payload::text AS \"Value\" FROM membership.stripe_events WHERE id IN ({"evt_erase_" + s.Tag}, {"evt_other_" + s.Tag}) ORDER BY id")
            .ToListAsync());
        Assert.Equal(["{}", "{\"customer\": \"cus_someone_else\"}"], payloads);

        // Audit is kept (and gained the erasure row, without personal data).
        var actions = await Host.AuditActionsAsync(s.Id.ToString());
        Assert.True(actions.Count > auditBefore);
        Assert.Contains("account.erased", actions);
        Assert.Contains("consent.changed", actions);
        var resolved = await Host.WithScoped(sp => sp.GetRequiredService<Ams.Audit.Infrastructure.AuditDbContext>()
            .AuditLog.AsNoTracking().Where(a => a.Action == "deletion_request.resolved").Select(a => a.Data).ToListAsync());
        Assert.Contains(resolved, d => d != null && d.Contains(s.Id.ToString(), StringComparison.Ordinal));
        var data = await Host.LastAuditDataAsync("account.erased", s.Id.ToString());
        Assert.Contains("Solicitud de la persona", data, StringComparison.Ordinal);
        Assert.DoesNotContain(s.Email, data, StringComparison.Ordinal);
        Assert.DoesNotContain(s.Tag, data, StringComparison.Ordinal);

        // A second erasure through the API finds nothing to erase.
        Assert.Equal(HttpStatusCode.NotFound, (await board.PostAsync($"/api/admin/privacy/accounts/{s.Id}/erase", Confirm(s.Username))).StatusCode);
    }

    [Fact]
    public async Task Erasure_deletes_the_bounce_records_of_every_address_of_the_person()
    {
        var s = await SeedAsync();
        using var member = s.Client;
        using var second = s.SecondSession;
        var guardian = $"tutor-{s.Tag}@example.test";
        var logged = $"antigua-{s.Tag}@example.test";
        var stranger = $"otra-{s.Tag}@example.test";
        await Host.SetMemberAsync(s.Id, m => m.GuardianEmail = guardian);
        await Host.AddMailLogAsync(s.Id, "sent", DateTimeOffset.UtcNow.AddDays(-3), logged);
        var gmailId = "bounce-" + s.Tag;
        await Host.WithScoped(async sp =>
        {
            var db = sp.GetRequiredService<Ams.Messaging.Infrastructure.MessagingDbContext>();
            foreach (var address in new[] { s.Email.ToLowerInvariant(), guardian, logged, stranger })
            {
                db.EmailBounces.Add(new Ams.Messaging.Domain.EmailBounce
                {
                    Id = Guid.CreateVersion7(),
                    GmailMessageId = gmailId,
                    Recipient = address,
                    Status = "5.1.1",
                    Permanent = true,
                    BouncedAt = DateTimeOffset.UtcNow,
                    CreatedAt = DateTimeOffset.UtcNow,
                });
            }

            return await db.SaveChangesAsync();
        });

        var report = await Host.WithScoped(sp => sp.GetRequiredService<AccountErasureService>().EraseAsync(s.Id, ErasureSources.Admin, "prueba", CancellationToken.None));

        Assert.Equal(3, report.BouncesDeleted);
        var left = await Host.WithScoped(sp => sp.GetRequiredService<Ams.Messaging.Infrastructure.MessagingDbContext>()
            .EmailBounces.AsNoTracking().Where(b => b.GmailMessageId == gmailId).Select(b => b.Recipient).ToListAsync());
        Assert.Equal([stranger], left);
        var audit = await Host.LastAuditDataAsync("account.erased", s.Id.ToString());
        Assert.NotNull(audit);
        Assert.Contains("\"bouncesDeleted\":3", audit.Replace(" ", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Running_the_erasure_again_is_harmless()
    {
        var s = await SeedAsync();
        using var member = s.Client;
        using var second = s.SecondSession;

        var first = await Host.WithScoped(sp => sp.GetRequiredService<AccountErasureService>().EraseAsync(s.Id, ErasureSources.Admin, "prueba", CancellationToken.None));
        var again = await Host.WithScoped(sp => sp.GetRequiredService<AccountErasureService>().EraseAsync(s.Id, ErasureSources.Admin, "prueba", CancellationToken.None));

        Assert.Equal(IdentityErasureOutcome.Erased, first.Identity);
        Assert.Equal(IdentityErasureOutcome.AlreadyErased, again.Identity);
        Assert.Equal(0, again.PaymentsDeleted);
        Assert.Equal(1, (await Host.AuditActionsAsync(s.Id.ToString())).Count(a => a == "account.erased"));
    }

    [Fact]
    public async Task Erasure_is_guarded_by_role_recent_authentication_confirmation_and_state()
    {
        var s = await SeedAsync();
        using var member = s.Client;
        using var second = s.SecondSession;
        var url = $"/api/admin/privacy/accounts/{s.Id}/erase";

        using (var anonymous = Host.NewClient())
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.SendAsync(HttpMethod.Post, url, Confirm(s.Username), csrf: false)).StatusCode);
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await member.PostAsync(url, Confirm(s.Username))).StatusCode);

        using (var editor = await Host.AdminAsync(AdminAuth.RoleContentEditor))
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await editor.PostAsync(url, Confirm(s.Username))).StatusCode);
        }

        using (var stale = await Host.AdminAsync(authMinutesAgo: 30))
        {
            var response = await stale.PostAsync(url, Confirm(s.Username));
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Equal(AdminAuth.ReauthRequiredCode, (await ApiClient.JsonAsync(response)).GetProperty("code").GetString());
        }

        using (var own = await Host.AdminAsync(accountId: s.Id))
        {
            var response = await own.PostAsync(url, Confirm(s.Username));
            Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
            Assert.Equal("cannot_erase_self", (await ApiClient.JsonAsync(response)).GetProperty("code").GetString());
        }

        using var board = await Host.AdminAsync();
        Assert.Equal("confirmation_mismatch", (await ApiClient.JsonAsync(await board.PostAsync(url, Confirm("otra.cuenta")))).GetProperty("code").GetString());
        Assert.Equal("confirmation_mismatch", (await ApiClient.JsonAsync(await board.PostAsync(url, new { reason = "motivo válido" }))).GetProperty("code").GetString());
        Assert.Equal("reason_required", (await ApiClient.JsonAsync(await board.PostAsync(url, new { confirm = s.Username, reason = "x" }))).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.NotFound, (await board.PostAsync($"/api/admin/privacy/accounts/{Guid.NewGuid()}/erase", Confirm("nadie"))).StatusCode);

        // Nothing changed so far.
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/me")).StatusCode);
        Assert.True(await Host.WithMembership(db => db.Members.AnyAsync(m => m.AccountId == s.Id)));

        // A current member must be terminated first.
        await Host.AddPeriodAsync(s.Id, DateTimeOffset.UtcNow.AddDays(-10), DateTimeOffset.UtcNow.AddDays(355), closed: false);
        var active = await board.PostAsync(url, Confirm(s.Username));
        Assert.Equal(HttpStatusCode.Conflict, active.StatusCode);
        Assert.Equal("membership_active", (await ApiClient.JsonAsync(active)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.OK, (await member.GetAsync("/api/me")).StatusCode);
    }

    [Fact]
    public async Task An_erased_account_cannot_be_found_by_the_privacy_state_query_as_active()
    {
        var s = await SeedAsync();
        using var member = s.Client;
        using var second = s.SecondSession;
        using var board = await Host.AdminAsync();
        Assert.Equal(HttpStatusCode.OK, (await board.PostAsync($"/api/admin/privacy/accounts/{s.Id}/erase", Confirm(s.Username))).StatusCode);

        var state = await Host.WithScoped(async sp => (await sp.GetRequiredService<IIdentityPrivacyApi>().GetPrivacyStatesAsync([s.Id]))[s.Id]);
        var export = await Host.WithScoped(sp => sp.GetRequiredService<IIdentityPrivacyApi>().ExportAsync(s.Id));
        var people = await Host.WithScoped(sp => sp.GetRequiredService<IIdentityApi>().GetPeopleAsync([s.Id]));

        Assert.True(state.IsErased);
        Assert.Null(export);
        Assert.Empty(people);
    }
}
