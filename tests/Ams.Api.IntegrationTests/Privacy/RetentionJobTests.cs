using System.Net;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Identity.Contracts;
using Ams.Identity.Infrastructure;
using Ams.Membership.Contracts;
using Ams.Membership.Infrastructure;
using Ams.Messaging.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests.Privacy;

/// <summary>M5 retention: ex-members anonymised after 5 years (on), inactive accounts and old e-mail log rows (to confirm: off by default).</summary>
[Collection(ApiTestGroup.Name)]
public sealed class RetentionJobTests(ApiFixture fixture)
{
    private static readonly TimeSpan SixYears = TimeSpan.FromDays(365 * 6 + 2);

    private static DateTimeOffset Ago(TimeSpan span) => DateTimeOffset.UtcNow - span;

    private static Task<RetentionRunResult> RunAsync(PrivacyHost host) =>
        host.WithScoped(sp => sp.GetRequiredService<IPrivacyJobs>().RunRetentionAsync());

    private static async Task<bool> IsErasedAsync(PrivacyHost host, Guid id) =>
        await host.WithIdentity(db => db.Accounts.AsNoTracking().Where(a => a.Id == id).Select(a => a.DeletedAt != null).SingleAsync());

    /// <summary>A former member whose last period ended <paramref name="endedAgo"/> ago, with a payment and a mail row.</summary>
    private static async Task<Guid> FormerMemberAsync(PrivacyHost host, TimeSpan endedAgo)
    {
        var (id, _) = await host.NewAccountAsync("Antiguo");
        await host.AddPeriodAsync(id, Ago(endedAgo + TimeSpan.FromDays(365)), Ago(endedAgo));
        await host.AddPaymentAsync(id, Ago(endedAgo + TimeSpan.FromDays(365)), "Pagador Antiguo", "87654321X");
        return id;
    }

    // ---- ex-members (5 years, confirmed) ----

    [Fact]
    public async Task Ex_members_are_anonymised_five_years_after_the_last_period_and_the_job_is_idempotent()
    {
        var host = PrivacyHost.Default(fixture);
        var old = await FormerMemberAsync(host, SixYears);
        var recent = await FormerMemberAsync(host, TimeSpan.FromDays(365 * 4));
        var (activeId, _) = await host.NewAccountAsync("Activo");
        await host.AddPeriodAsync(activeId, Ago(SixYears + TimeSpan.FromDays(365)), Ago(SixYears));
        await host.AddPeriodAsync(activeId, Ago(TimeSpan.FromDays(20)), DateTimeOffset.UtcNow.AddDays(345), closed: false); // renewed long after
        var (subscribedId, _) = await host.NewAccountAsync("Suscrito");
        await host.AddPeriodAsync(subscribedId, Ago(SixYears + TimeSpan.FromDays(365)), Ago(SixYears));
        await host.WithMembership(async db =>
        {
            db.Subscriptions.Add(new Subscription
            {
                Id = Guid.CreateVersion7(),
                AccountId = subscribedId,
                StripeCustomerId = "cus_ret",
                StripeSubscriptionId = "sub_ret_" + Guid.NewGuid().ToString("N")[..10],
                Status = "active",
                CreatedAt = Ago(SixYears),
                UpdatedAt = Ago(SixYears),
            });
            await db.SaveChangesAsync();
            return 0;
        });
        var (boardId, _) = await host.NewAccountAsync("Junta");
        await host.AddPeriodAsync(boardId, Ago(SixYears + TimeSpan.FromDays(365)), Ago(SixYears));
        await host.WithIdentity(async db =>
        {
            db.AccountRoles.Add(new AccountRole { Id = Guid.CreateVersion7(), AccountId = boardId, Role = "board", GrantedAt = DateTimeOffset.UtcNow, Source = "manual" });
            await db.SaveChangesAsync();
            return 0;
        });

        var first = await RunAsync(host);

        Assert.True(first.ExMembersErased >= 1);
        Assert.True(await IsErasedAsync(host, old));
        Assert.False(await IsErasedAsync(host, recent));
        Assert.False(await IsErasedAsync(host, activeId));
        Assert.False(await IsErasedAsync(host, subscribedId));
        Assert.False(await IsErasedAsync(host, boardId));

        // Everything of the account is deleted (board decision 2026-12-12); the payment is kept only in the encrypted legal
        // record, which lives until 6 years after the last fact (the period ended 6 years ago, so it would already be due: none).
        Assert.False(await host.WithMembership(db => db.Payments.AnyAsync(p => p.AccountId == old)));
        Assert.Contains("\"source\": \"retention_ex_member\"", await host.LastAuditDataAsync("account.erased", old.ToString()), StringComparison.Ordinal);

        // Second run: nothing more happens to the same accounts, no second audit row.
        await RunAsync(host);
        Assert.Equal(1, (await host.AuditActionsAsync(old.ToString())).Count(a => a == "account.erased"));
        Assert.False(await IsErasedAsync(host, recent));
    }

    [Fact]
    public async Task A_dry_run_only_counts()
    {
        var host = PrivacyHost.DryRun(fixture);
        var old = await FormerMemberAsync(host, SixYears);
        var (inactive, _) = await host.NewAccountAsync("InactivaSeca");
        await host.AgeAccountAsync(inactive, TimeSpan.FromDays(365 * 3));

        var result = await RunAsync(host);

        Assert.True(result.ExMembersErased >= 1);
        Assert.True(result.InactiveWarned >= 1);
        Assert.False(await IsErasedAsync(host, old));
        Assert.False(await IsErasedAsync(host, inactive));
        Assert.Empty(host.Mails.For(inactive));
        Assert.False(await host.WithMembership(db => db.RetentionNotices.AnyAsync(n => n.AccountId == inactive)));
    }

    // ---- inactive accounts and e-mail log (on by default since 2026-12-12; switched off here) ----

    [Fact]
    public async Task Rules_switched_off_do_nothing()
    {
        var host = PrivacyHost.Default(fixture);
        var (inactive, _) = await host.NewAccountAsync("InactivaDefecto");
        await host.AgeAccountAsync(inactive, TimeSpan.FromDays(365 * 3));
        var oldMail = await host.AddMailLogAsync(inactive, "sent", Ago(TimeSpan.FromDays(200)), "viejo@example.test");

        var result = await RunAsync(host);
        var scrubbed = await host.WithScoped(sp => sp.GetRequiredService<IEmailRetentionJob>().ScrubOldAsync());

        Assert.Equal(0, result.InactiveWarned);
        Assert.Equal(0, result.InactiveErased);
        Assert.Equal(0, scrubbed);
        Assert.False(await IsErasedAsync(host, inactive));
        Assert.Empty(host.Mails.For(inactive));
        Assert.False(await host.WithMembership(db => db.RetentionNotices.AnyAsync(n => n.AccountId == inactive)));
        Assert.Null((await host.MailLogAsync(oldMail)).ScrubbedAt);
    }

    [Fact]
    public async Task Inactive_accounts_are_warned_once_and_erased_after_the_grace_period()
    {
        var host = PrivacyHost.AllRetention(fixture);
        var (inactive, email) = await host.NewAccountAsync("InactivaAviso");
        await host.AgeAccountAsync(inactive, TimeSpan.FromDays(365 * 3));
        var (fresh, _) = await host.NewAccountAsync("Reciente"); // created now: not inactive
        var (member, _) = await host.NewAccountAsync("SocioInactivo");
        await host.AgeAccountAsync(member, TimeSpan.FromDays(365 * 3));
        await host.AddPeriodAsync(member, Ago(TimeSpan.FromDays(365 * 3)), Ago(TimeSpan.FromDays(365 * 2))); // ex-member rule, not this one

        var first = await RunAsync(host);

        Assert.True(first.InactiveWarned >= 1);
        var notice = Assert.Single(host.Mails.For(inactive));
        Assert.Equal("membership/inactive-account-notice", notice.Template);
        Assert.Equal([email], notice.To);
        Assert.False(await IsErasedAsync(host, inactive));
        Assert.Empty(host.Mails.For(fresh));
        Assert.Empty(host.Mails.For(member));

        // Same day again: not warned twice, not erased yet.
        await RunAsync(host);
        Assert.Single(host.Mails.For(inactive));
        Assert.False(await IsErasedAsync(host, inactive));

        // After the 30-day grace period: erased.
        await host.WithMembership(db => db.RetentionNotices
            .Where(n => n.AccountId == inactive)
            .ExecuteUpdateAsync(s => s.SetProperty(n => n.NotifiedAt, Ago(TimeSpan.FromDays(31)))));
        var last = await RunAsync(host);

        Assert.True(last.InactiveErased >= 1);
        Assert.True(await IsErasedAsync(host, inactive));
        Assert.False(await IsErasedAsync(host, fresh));
        Assert.False(await IsErasedAsync(host, member));
        Assert.Contains("\"source\": \"retention_inactive\"", await host.LastAuditDataAsync("account.erased", inactive.ToString()), StringComparison.Ordinal);
    }

    private static async Task<TemplatedEmail> WaitForMailAsync(PrivacyHost host, Guid account, string template)
    {
        // Identity mails go through a background queue: give it a moment.
        for (var i = 0; i < 50; i++)
        {
            var mail = host.Mails.All.LastOrDefault(m => m.AccountId == account && m.Template == template);
            if (mail is not null)
            {
                return mail;
            }

            await Task.Delay(100);
        }

        throw new Xunit.Sdk.XunitException($"no {template} mail for the account");
    }

    [Fact]
    public async Task A_year_without_signing_in_warns_then_deactivates_and_the_link_reactivates()
    {
        var host = PrivacyHost.AllRetention(fixture);
        var (account, email) = await host.NewAccountAsync("Desactivar");
        await host.AgeAccountAsync(account, TimeSpan.FromDays(400));

        var first = await RunAsync(host);

        Assert.True(first.DeactivationWarned >= 1);
        var notice = Assert.Single(host.Mails.For(account));
        Assert.Equal("membership/deactivation-notice", notice.Template);
        Assert.Equal([email], notice.To);

        // Not yet: the 30 days have not passed.
        Assert.Equal(0, (await RunAsync(host)).Deactivated);
        Assert.Single(host.Mails.For(account));

        await host.WithMembership(db => db.RetentionNotices
            .Where(n => n.AccountId == account)
            .ExecuteUpdateAsync(x => x.SetProperty(n => n.NotifiedAt, Ago(TimeSpan.FromDays(31)))));
        var later = await RunAsync(host);

        Assert.True(later.Deactivated >= 1);
        Assert.NotNull(await host.WithIdentity(db => db.Accounts.Where(a => a.Id == account).Select(a => a.DeactivatedAt).SingleAsync()));
        Assert.False(await IsErasedAsync(host, account));
        var deactivatedMail = await WaitForMailAsync(host, account, "identity/account-deactivated");

        // The right password is told the account is inactive (a wrong one gets the usual answer).
        using var client = host.NewClient();
        var refused = await client.LoginAsync(email, AuthHost.Password);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("account_inactive", (await ApiClient.JsonAsync(refused)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.LoginAsync(email, AuthHost.Password + "x")).StatusCode);

        // "Reenviar el correo de activación" needs the password too and mails a new link (the old one stops working).
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync("/api/auth/reactivation/resend", new { email, password = "mal" })).StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, (await client.PostAsync("/api/auth/reactivation/resend", new { email, password = AuthHost.Password })).StatusCode);
        string LinkToken(TemplatedEmail mail) => new Uri((string)mail.Model["link"]!).Query.Split("token=")[1];
        var oldToken = Uri.UnescapeDataString(LinkToken(deactivatedMail));
        await Task.Delay(300);
        var newToken = Uri.UnescapeDataString(LinkToken(await WaitForMailAsync(host, account, "identity/account-deactivated")));
        Assert.NotEqual(oldToken, newToken);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsync("/api/auth/reactivate", new { token = oldToken })).StatusCode);

        var reactivated = await client.PostAsync("/api/auth/reactivate", new { token = newToken });
        Assert.Equal(HttpStatusCode.OK, reactivated.StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.LoginAsync(email, AuthHost.Password)).StatusCode);
        Assert.Contains("account.reactivated", await host.AuditActionsAsync(account.ToString()));

        // The reactivation counts as activity: nothing happens on the next run.
        await RunAsync(host);
        Assert.Single(host.Mails.For(account));
        Assert.Null(await host.WithIdentity(db => db.Accounts.Where(a => a.Id == account).Select(a => a.DeactivatedAt).SingleAsync()));
    }

    [Fact]
    public async Task Old_email_log_rows_are_blanked_once_when_the_rule_is_on()
    {
        var host = PrivacyHost.AllRetention(fixture);
        var (account, _) = await host.NewAccountAsync("CorreosViejos");
        var old = await host.AddMailLogAsync(account, "sent", Ago(TimeSpan.FromDays(100)), "viejo-log@example.test", "Asunto viejo");
        var oldQueued = await host.AddMailLogAsync(account, "queued", Ago(TimeSpan.FromDays(100)), "pendiente-log@example.test");
        var recent = await host.AddMailLogAsync(account, "sent", Ago(TimeSpan.FromDays(10)), "reciente-log@example.test", "Asunto reciente");

        var count = await host.WithScoped(sp => sp.GetRequiredService<IEmailRetentionJob>().ScrubOldAsync());

        Assert.True(count >= 1);
        var oldRow = await host.MailLogAsync(old);
        Assert.Equal("[]", oldRow.Recipients);
        Assert.Equal(string.Empty, oldRow.Subject);
        Assert.NotNull(oldRow.ScrubbedAt);
        Assert.Equal("sent", oldRow.Status);
        Assert.Equal("membership/welcome", oldRow.Template);
        Assert.Contains("pendiente-log@example.test", (await host.MailLogAsync(oldQueued)).Recipients, StringComparison.Ordinal); // still to be sent
        Assert.Contains("reciente-log@example.test", (await host.MailLogAsync(recent)).Recipients, StringComparison.Ordinal);

        // Idempotent: the same row is not touched again.
        var stamp = oldRow.ScrubbedAt;
        await host.WithScoped(sp => sp.GetRequiredService<IEmailRetentionJob>().ScrubOldAsync());
        Assert.Equal(stamp, (await host.MailLogAsync(old)).ScrubbedAt);
    }
}
