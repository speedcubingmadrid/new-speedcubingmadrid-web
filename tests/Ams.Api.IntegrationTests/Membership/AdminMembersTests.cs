#pragma warning disable CA1861 // inline expected arrays in assertions are fine
using System.Globalization;
using System.Net;
using System.Text.Json;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Membership.Contracts;
using Ams.Membership.Infrastructure;
using Ams.SharedKernel.Domain;
using Ams.SharedKernel.Security;
using Ams.Stripe;
using ClosedXML.Excel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Api.IntegrationTests.Membership;

/// <summary>M4 (Membership side): <c>/api/admin/members</c>, dashboard, manual grant/termination, export, reveal.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class AdminMembersTests(ApiFixture fixture)
{
    private AdminMembersHost Host => AdminMembersHost.Shared(fixture);

    private static CancellationToken Ct => CancellationToken.None;

    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Token() => new([.. Guid.NewGuid().ToString("N")[..8].Select(c => (char)(c is >= (char)48 and <= (char)57 ? c + 49 : c))]);

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static async Task<string> Code(HttpResponseMessage response) =>
        (await ApiClient.JsonAsync(response)).GetProperty("code").GetString()!;

    /// <summary>Account with a unique last name, a birth date and one open period.</summary>
    private async Task<(Guid Id, string Email)> SeedAsync(string lastName, int ageYears, int startDaysAgo = 100, int endDaysAhead = 265, string cause = BillingValues.CauseJoin, string firstName = "Ana")
    {
        var account = await Host.NewAccountAsync(lastName, Today.AddYears(-ageYears).AddDays(-3), firstName);
        await Host.AddPeriodAsync(account.Id, Now.AddDays(-startDaysAgo), Now.AddDays(endDaysAhead), cause);
        return account;
    }

    private Task<int> AddSubscriptionAsync(Guid account, string status, bool cancelAtPeriodEnd = false, string? stripeId = null) =>
        Host.WithMembership(async db =>
        {
            db.Subscriptions.Add(new Subscription
            {
                Id = Guid.CreateVersion7(),
                AccountId = account,
                StripeCustomerId = "cus_x",
                StripeSubscriptionId = stripeId ?? "sub_it_" + Guid.NewGuid().ToString("N")[..12],
                Status = status,
                CancelAtPeriodEnd = cancelAtPeriodEnd,
                CreatedAt = Now,
                UpdatedAt = Now,
            });
            await db.SaveChangesAsync();
            return 0;
        });

    // ---- permission matrix ----

    [Theory]
    [InlineData("GET", "/api/admin/members")]
    [InlineData("GET", "/api/admin/dashboard")]
    [InlineData("POST", "/api/admin/members/export")]
    public async Task Anonymous_requests_are_unauthorized(string method, string url)
    {
        using var client = Host.NewClient();
        var response = await client.SendAsync(new HttpMethod(method), url, method == "POST" ? new { format = "csv" } : null, csrf: false);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task A_member_session_without_the_admin_cookie_is_unauthorized()
    {
        var account = await Host.NewAccountAsync("Socio" + Token());
        using var client = Host.NewClient();
        await client.SignInAsync(account.Email);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/admin/members")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync($"/api/admin/members/{account.Id}")).StatusCode);
    }

    [Fact]
    public async Task The_content_editor_role_cannot_use_any_member_endpoint_but_the_board_can()
    {
        var token = Token();
        var member = await SeedAsync("Perm" + token, 30);
        using var editor = await Host.AdminAsync(AdminAuth.RoleContentEditor);
        foreach (var (method, url) in new[]
        {
            ("GET", "/api/admin/members"),
            ("GET", "/api/admin/dashboard"),
            ("GET", $"/api/admin/members/{member.Id}"),
            ("POST", $"/api/admin/members/{member.Id}/reveal"),
            ("POST", "/api/admin/members/export"),
            ("POST", $"/api/admin/members/{member.Id}/terminate"),
        })
        {
            var response = await editor.SendAsync(new HttpMethod(method), url, method == "POST" ? new { } : null);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        using var board = await Host.AdminAsync();
        var list = await board.GetAsync("/api/admin/members?q=" + token);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal("no-store", list.Headers.CacheControl?.ToString());
        Assert.Equal(HttpStatusCode.OK, (await board.GetAsync("/api/admin/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await board.GetAsync($"/api/admin/members/{member.Id}")).StatusCode);
    }

    // ---- list ----

    [Fact]
    public async Task The_list_filters_sorts_and_pages_in_memory()
    {
        var token = Token();
        var a = await SeedAsync("A" + token, 30, startDaysAgo: 800);
        var b = await SeedAsync("B" + token, 16, cause: BillingValues.CauseManual);
        var c = await Host.NewAccountAsync("C" + token, Today.AddYears(-40));
        await Host.AddPeriodAsync(c.Id, Now.AddDays(-500), Now.AddDays(-135), BillingValues.CauseRenewal, closed: true);
        await AddSubscriptionAsync(a.Id, "active");
        using var board = await Host.AdminAsync();

        var all = await ApiClient.JsonAsync(await board.GetAsync("/api/admin/members?q=" + token));
        Assert.Equal(3, all.GetProperty("total").GetInt32());
        Assert.Equal(new[] { "A" + token, "B" + token, "C" + token }, all.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("lastName").GetString()).ToArray());

        var first = all.GetProperty("items")[0];
        Assert.Equal("member", first.GetProperty("state").GetString());
        Assert.True(first.GetProperty("renewsAutomatically").GetBoolean());
        Assert.Equal("stripe", first.GetProperty("origin").GetString());
        Assert.False(first.GetProperty("isMinor").GetBoolean());
        Assert.Equal(a.Email, first.GetProperty("email").GetString());
        Assert.Equal(Date(DateOnly.FromDateTime(Now.AddDays(-800).UtcDateTime)).Length, first.GetProperty("memberSince").GetString()!.Length);

        async Task<JsonElement> Query(string filter) => await ApiClient.JsonAsync(await board.GetAsync($"/api/admin/members?q={token}&{filter}"));
        Assert.Equal(2, (await Query("state=member")).GetProperty("total").GetInt32());
        Assert.Equal(1, (await Query("state=expired")).GetProperty("total").GetInt32());
        var manual = await Query("origin=manual");
        Assert.Equal(1, manual.GetProperty("total").GetInt32());
        Assert.True(manual.GetProperty("items")[0].GetProperty("isMinor").GetBoolean());
        Assert.Equal(1, (await Query("minor=true")).GetProperty("total").GetInt32());
        Assert.Equal(2, (await Query("minor=false")).GetProperty("total").GetInt32());
        Assert.Equal(1, (await Query($"joinedTo={Date(Today.AddDays(-700))}")).GetProperty("total").GetInt32());
        Assert.Equal(2, (await Query($"joinedFrom={Date(Today.AddDays(-700))}&joinedTo={Date(Today)}")).GetProperty("total").GetInt32());

        var page2 = await Query("pageSize=2&page=2");
        Assert.Equal((3, 2, 2, 1), (page2.GetProperty("total").GetInt32(), page2.GetProperty("page").GetInt32(), page2.GetProperty("pageSize").GetInt32(), page2.GetProperty("items").GetArrayLength()));

        Assert.Equal(1, (await ApiClient.JsonAsync(await board.GetAsync("/api/admin/members?q=" + a.Email.ToUpperInvariant()))).GetProperty("total").GetInt32());
        Assert.Equal("state_invalid", await Code(await board.GetAsync("/api/admin/members?state=nope")));
        Assert.Equal("origin_invalid", await Code(await board.GetAsync("/api/admin/members?origin=nope")));
    }

    [Fact]
    public async Task The_dashboard_counts_states_joins_and_endings()
    {
        using var board = await Host.AdminAsync();
        var before = await ApiClient.JsonAsync(await board.GetAsync("/api/admin/dashboard"));

        var token = Token();
        await SeedAsync("DA" + token, 30, startDaysAgo: 1); // joined recently
        var scheduled = await SeedAsync("DB" + token, 30);
        await AddSubscriptionAsync(scheduled.Id, "active", cancelAtPeriodEnd: true);
        var pending = await SeedAsync("DC" + token, 15);
        await AddSubscriptionAsync(pending.Id, "past_due");
        var ended = await Host.NewAccountAsync("DD" + token, Today.AddYears(-30));
        await Host.AddPeriodAsync(ended.Id, Now.AddDays(-380), Now.AddDays(-15), closed: true);
        await Host.WithMembership(async db =>
        {
            var period = await db.Periods.SingleAsync(p => p.AccountId == ended.Id);
            period.ClosedAt = Now.AddDays(-5);
            await db.SaveChangesAsync();
            return 0;
        });

        var after = await ApiClient.JsonAsync(await board.GetAsync("/api/admin/dashboard"));
        int Delta(string name) => after.GetProperty(name).GetInt32() - before.GetProperty(name).GetInt32();
        Assert.Equal(3, Delta("activeMembers"));
        Assert.Equal(1, Delta("scheduledCancellations"));
        Assert.Equal(1, Delta("paymentPending"));
        Assert.Equal(1, Delta("joinedLast30Days"));
        Assert.Equal(1, Delta("endedLast30Days"));
        Assert.Equal(1, Delta("minors"));
    }

    // ---- file, reveal, historical since ----

    [Fact]
    public async Task The_file_shows_periods_payments_consents_and_hides_sensitive_values_until_revealed()
    {
        var token = Token();
        var account = await SeedAsync("File" + token, 16);
        await Host.SetMemberAsync(account.Id, m =>
        {
            m.Nif = "12345678Z";
            m.Phone = "600111222";
            m.GuardianName = "Marta Gómez";
            m.GuardianNif = "87654321X";
            m.GuardianEmail = "marta@example.test";
            m.Level = "socio";
            m.Source = "manual";
        });
        await Host.GrantPublishDataAsync(account.Id);
        using var board = await Host.AdminAsync(email: "junta@example.test");

        var response = await board.GetAsync($"/api/admin/members/{account.Id}");
        var body = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain("12345678Z", body, StringComparison.Ordinal);
        Assert.DoesNotContain("600111222", body, StringComparison.Ordinal);
        Assert.DoesNotContain("marta@example.test", body, StringComparison.Ordinal);
        var file = JsonDocument.Parse(body).RootElement;
        Assert.Equal("member", file.GetProperty("state").GetString());
        Assert.True(file.GetProperty("hasNif").GetBoolean());
        Assert.True(file.GetProperty("hasPhone").GetBoolean());
        Assert.True(file.GetProperty("hasGuardian").GetBoolean());
        Assert.Equal(1, file.GetProperty("periods").GetArrayLength());
        Assert.Equal("join", file.GetProperty("periods")[0].GetProperty("cause").GetString());
        var consents = file.GetProperty("consents");
        Assert.Contains(consents.GetProperty("current").EnumerateArray(), c => c.GetProperty("type").GetString() == "publish_data" && c.GetProperty("granted").GetBoolean());
        Assert.Equal(1, consents.GetProperty("history").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, file.GetProperty("subscription").ValueKind);
        Assert.False(string.IsNullOrEmpty(file.GetProperty("version").GetString()));

        var reveal = await board.PostAsync($"/api/admin/members/{account.Id}/reveal", new { fields = new[] { "nif", "guardian" }, reason = "Gestionar baja por teléfono" });
        Assert.Equal(HttpStatusCode.OK, reveal.StatusCode);
        var revealed = await ApiClient.JsonAsync(reveal);
        Assert.Equal("12345678Z", revealed.GetProperty("nif").GetString());
        Assert.Equal(JsonValueKind.Null, revealed.GetProperty("phone").ValueKind);
        Assert.Equal("Marta Gómez", revealed.GetProperty("guardian").GetProperty("name").GetString());
        Assert.Equal("no-store", reveal.Headers.CacheControl?.ToString());

        var audit = await Host.AuditAsync(account.Id.ToString());
        var view = Assert.Single(audit, a => a.Action == "sensitive.view");
        Assert.Contains("Gestionar baja por teléfono", view.Data, StringComparison.Ordinal);
        Assert.DoesNotContain("12345678Z", view.Data, StringComparison.Ordinal);

        Assert.Equal("reason_required", await Code(await board.PostAsync($"/api/admin/members/{account.Id}/reveal", new { fields = new[] { "nif" }, reason = "x" })));
        Assert.Equal("invalid_fields", await Code(await board.PostAsync($"/api/admin/members/{account.Id}/reveal", new { fields = new[] { "birthDate" }, reason = "motivo válido" })));
        Assert.Equal(HttpStatusCode.NotFound, (await board.GetAsync($"/api/admin/members/{Guid.NewGuid()}")).StatusCode);
    }

    [Fact]
    public async Task Historical_since_is_edited_with_a_reason_and_optimistic_concurrency()
    {
        var account = await SeedAsync("Hist" + Token(), 30);
        using var board = await Host.AdminAsync();
        var file = await ApiClient.JsonAsync(await board.GetAsync($"/api/admin/members/{account.Id}"));
        var version = file.GetProperty("version").GetString();
        Assert.False(string.IsNullOrEmpty(version));

        var ok = await board.PutAsync($"/api/admin/members/{account.Id}/historical-since", new { date = "2015-03-01", reason = "Socio fundador según el libro de altas", version });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        var newVersion = (await ApiClient.JsonAsync(ok)).GetProperty("version").GetString();
        Assert.NotEqual(version, newVersion);

        var again = await ApiClient.JsonAsync(await board.GetAsync($"/api/admin/members/{account.Id}"));
        Assert.Equal("2015-03-01", again.GetProperty("historicalSince").GetString());
        Assert.Equal("Socio fundador según el libro de altas", again.GetProperty("historicalSinceReason").GetString());
        Assert.Equal(newVersion, again.GetProperty("version").GetString());

        var stale = await board.PutAsync($"/api/admin/members/{account.Id}/historical-since", new { date = "2016-01-01", reason = "otro motivo", version });
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("concurrency_conflict", await Code(stale));

        Assert.Equal(HttpStatusCode.OK, (await board.PutAsync($"/api/admin/members/{account.Id}/historical-since", new { date = "2016-01-01", reason = "otro motivo", version = newVersion })).StatusCode);
        Assert.Equal("reason_required", await Code(await board.PutAsync($"/api/admin/members/{account.Id}/historical-since", new { date = "2016-01-01", reason = "", version = newVersion })));
        Assert.Equal("date_out_of_range", await Code(await board.PutAsync($"/api/admin/members/{account.Id}/historical-since", new { date = Date(Today.AddDays(5)), reason = "motivo", version = newVersion })));

        var audit = await Host.AuditAsync(account.Id.ToString());
        Assert.Equal(2, audit.Count(a => a.Action == "member.historical_since_changed"));
        Assert.All(audit.Where(a => a.Action == "member.historical_since_changed"), a => Assert.Equal("junta@example.test", a.Actor));
    }

    // ---- manual membership ----

    [Fact]
    public async Task A_manual_membership_of_an_adult_without_nif_is_refused()
    {
        var account = await Host.NewAccountAsync("SinNif" + Token(), Today.AddYears(-30), withNif: false);
        using var board = await Host.AdminAsync(accountId: Guid.NewGuid());

        var response = await board.PostAsync($"/api/admin/members/{account.Id}/manual-membership", new { paidOn = Date(Today), amount = 10, method = "cash" });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("nif_required", (await ApiClient.JsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_manual_membership_opens_a_12_month_period_and_a_manual_payment()
    {
        var account = await Host.NewAccountAsync("Manual" + Token(), Today.AddYears(-30));
        var admin = await Host.NewAccountAsync("Junta" + Token());
        using var board = await Host.AdminAsync(accountId: admin.Id);
        var paidOn = Today.AddDays(-2);

        var response = await board.PostAsync($"/api/admin/members/{account.Id}/manual-membership", new { paidOn = Date(paidOn), amount = 10, method = "bizum", note = "En mano en el torneo", sendWelcome = true });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await ApiClient.JsonAsync(response);
        Assert.False(json.GetProperty("renewal").GetBoolean());
        Assert.True(json.GetProperty("welcomeQueued").GetBoolean());

        var period = await Host.WithMembership(db => db.Periods.AsNoTracking().SingleAsync(p => p.AccountId == account.Id));
        Assert.Equal(BillingValues.CauseManual, period.Cause);
        Assert.Equal(Ams.Membership.Domain.PeriodCalculator.EndOfPeriod(period.StartsAt), period.EndsAt);
        Assert.Equal(paidOn, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(period.StartsAt, TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid")).DateTime));
        var payment = await Host.WithMembership(db => db.Payments.AsNoTracking().SingleAsync(p => p.AccountId == account.Id));
        Assert.Equal(("manual", "bizum", 10m, 10m, "paid", admin.Id), (payment.Source, payment.Method, payment.AmountGross, payment.AmountNet, payment.Status, payment.RecordedByAccountId));
        Assert.Equal(period.PaymentId, payment.Id);
        var member = await Host.WithMembership(db => db.Members.AsNoTracking().SingleAsync(m => m.AccountId == account.Id));
        Assert.Equal(("socio", "manual"), (member.Level, member.Source));
        Assert.Equal(1, await Host.OutboxCountAsync(account.Id, nameof(MembershipStarted)));
        Assert.Contains(Host.Mails.For(account.Id), m => m.Template == "membership/welcome");

        var file = await ApiClient.JsonAsync(await board.GetAsync($"/api/admin/members/{account.Id}"));
        Assert.Equal("member", file.GetProperty("state").GetString());
        Assert.Equal("manual", file.GetProperty("payments")[0].GetProperty("source").GetString());

        var audit = Assert.Single(await Host.AuditAsync(account.Id.ToString()), a => a.Action == "membership.manual_granted");
        Assert.Equal("junta@example.test", audit.Actor);

        // Already a member on that date (period far from its end): 409.
        var second = await board.PostAsync($"/api/admin/members/{account.Id}/manual-membership", new { paidOn = Date(Today), amount = 10, method = "cash" });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("already_member", await Code(second));
        Assert.Single(await Host.WithMembership(db => db.Periods.Where(p => p.AccountId == account.Id).ToListAsync()));
    }

    [Fact]
    public async Task A_manual_renewal_inside_the_last_30_days_is_contiguous_and_publishes_a_renewal()
    {
        var account = await Host.NewAccountAsync("Renew" + Token(), Today.AddYears(-30));
        await Host.AddPeriodAsync(account.Id, Now.AddDays(-340), Now.AddDays(25), BillingValues.CauseManual);
        using var board = await Host.AdminAsync();

        var response = await board.PostAsync($"/api/admin/members/{account.Id}/manual-membership", new { paidOn = Date(Today), amount = 12.5, method = "transfer" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await ApiClient.JsonAsync(response)).GetProperty("renewal").GetBoolean());
        var periods = await Host.WithMembership(db => db.Periods.AsNoTracking().Where(p => p.AccountId == account.Id).OrderBy(p => p.StartsAt).ToListAsync());
        Assert.Equal(2, periods.Count);
        Assert.Equal(periods[0].EndsAt, periods[1].StartsAt);
        Assert.Equal(1, await Host.OutboxCountAsync(account.Id, nameof(MembershipRenewed)));
        Assert.Empty(Host.Mails.For(account.Id)); // sendWelcome defaults to false
    }

    [Theory]
    [InlineData("""{"paidOn":"2026-01-01","amount":-1,"method":"cash"}""", "amount_invalid")]
    [InlineData("""{"paidOn":"2026-01-01","amount":10,"method":"card"}""", "method_invalid")]
    [InlineData("""{"amount":10,"method":"cash"}""", "date_out_of_range")]
    [InlineData("""{"paidOn":"1999-01-01","amount":10,"method":"cash"}""", "date_out_of_range")]
    public async Task Invalid_manual_memberships_are_rejected(string json, string code)
    {
        var account = await Host.NewAccountAsync("Bad" + Token(), Today.AddYears(-30));
        using var board = await Host.AdminAsync();
        using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
        var response = await board.SendAsync(HttpMethod.Post, $"/api/admin/members/{account.Id}/manual-membership", content: content);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(code, await Code(response));
        Assert.Empty(await Host.WithMembership(db => db.Periods.Where(p => p.AccountId == account.Id).ToListAsync()));
        Assert.Equal(HttpStatusCode.NotFound, (await board.PostAsync($"/api/admin/members/{Guid.NewGuid()}/manual-membership", new { paidOn = Date(Today), amount = 10, method = "cash" })).StatusCode);
    }

    // ---- termination ----

    private async Task<(Guid Account, string StripeSubscriptionId)> SubscribedMemberAsync()
    {
        var account = await Host.NewAccountAsync("Term" + Token(), Today.AddYears(-30));
        var session = await Host.Fake.CreateSubscriptionCheckoutAsync(
            new CreateCheckoutSessionRequest(null, "t@example.test", account.Id.ToString(), new Dictionary<string, string> { ["kind"] = "membership", ["account_id"] = account.Id.ToString() }, "https://localhost/ok", "https://localhost/ko"),
            Ct);
        var done = Host.Fake.CompleteCheckout(session.Id, "Ana García");
        await Host.AddPeriodAsync(account.Id, Now.AddDays(-10), Now.AddDays(355));
        await AddSubscriptionAsync(account.Id, "active", stripeId: done.SubscriptionId);
        return (account.Id, done.SubscriptionId);
    }

    [Fact]
    public async Task Terminating_immediately_cancels_the_subscription_closes_the_period_and_publishes_the_end()
    {
        var (account, stripeId) = await SubscribedMemberAsync();
        using var board = await Host.AdminAsync();

        var response = await board.PostAsync($"/api/admin/members/{account}/terminate", new { effective = "immediate", reason = "Baja a petición del socio", stripeAction = "cancel", sendEmail = true });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await ApiClient.JsonAsync(response)).GetProperty("stripeCancelled").GetBoolean());

        Assert.Equal("canceled", Host.Fake.Subscriptions[stripeId].Status);
        var period = await Host.WithMembership(db => db.Periods.AsNoTracking().SingleAsync(p => p.AccountId == account));
        Assert.NotNull(period.ClosedAt);
        Assert.Equal((BillingValues.EndTerminated, "Baja a petición del socio"), (period.EndCause, period.EndReason));
        Assert.True(period.EndsAt <= DateTimeOffset.UtcNow);
        var ended = Assert.Single(await Host.WithMembership(db => db.Subscriptions.AsNoTracking().Where(s => s.AccountId == account).ToListAsync()));
        Assert.Equal("canceled", ended.Status);
        Assert.Equal(1, await Host.OutboxCountAsync(account, nameof(MembershipEnded)));
        Assert.Contains(Host.Mails.For(account), m => m.Template == "membership/ended");
        var file = await ApiClient.JsonAsync(await board.GetAsync($"/api/admin/members/{account}"));
        Assert.Equal("expired", file.GetProperty("state").GetString());

        var again = await board.PostAsync($"/api/admin/members/{account}/terminate", new { effective = "immediate", reason = "otra vez" });
        Assert.Equal("not_member", await Code(again));
    }

    [Fact]
    public async Task Terminating_at_period_end_schedules_the_cancellation_and_keeps_the_period_open()
    {
        var (account, stripeId) = await SubscribedMemberAsync();
        using var board = await Host.AdminAsync();

        var response = await board.PostAsync($"/api/admin/members/{account}/terminate", new { effective = "period_end", reason = "Se muda de país" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(Host.Fake.Subscriptions[stripeId].CancelAtPeriodEnd);
        var period = await Host.WithMembership(db => db.Periods.AsNoTracking().SingleAsync(p => p.AccountId == account));
        Assert.Null(period.ClosedAt);
        Assert.Equal("Se muda de país", period.EndReason);
        var file = await ApiClient.JsonAsync(await board.GetAsync($"/api/admin/members/{account}"));
        Assert.Equal("scheduled_cancellation", file.GetProperty("state").GetString());
        Assert.True(file.GetProperty("terminationScheduled").GetBoolean());
        Assert.Equal(0, await Host.OutboxCountAsync(account, nameof(MembershipEnded)));
    }

    [Fact]
    public async Task Terminating_with_stripe_action_keep_leaves_the_subscription_alone()
    {
        var (account, stripeId) = await SubscribedMemberAsync();
        using var board = await Host.AdminAsync();
        var response = await board.PostAsync($"/api/admin/members/{account}/terminate", new { effective = "immediate", reason = "Cancelada ya en Stripe", stripeAction = "none" });
        Assert.False((await ApiClient.JsonAsync(response)).GetProperty("stripeCancelled").GetBoolean());
        Assert.Equal("active", Host.Fake.Subscriptions[stripeId].Status);
    }

    [Fact]
    public async Task A_stripe_failure_changes_nothing_locally()
    {
        var (account, _) = await SubscribedMemberAsync();
        using var board = await Host.AdminAsync();
        Host.Fake.FailWith = new StripeGatewayException("down", httpStatus: 503);
        try
        {
            var response = await board.PostAsync($"/api/admin/members/{account}/terminate", new { effective = "immediate", reason = "Baja a petición" });
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            Assert.Equal("provider_unavailable", await Code(response));
        }
        finally
        {
            Host.Fake.FailWith = null;
        }

        var period = await Host.WithMembership(db => db.Periods.AsNoTracking().SingleAsync(p => p.AccountId == account));
        Assert.Null(period.ClosedAt);
        Assert.Equal(0, await Host.OutboxCountAsync(account, nameof(MembershipEnded)));
    }

    [Fact]
    public async Task Terminating_a_manual_member_at_period_end_makes_the_expiry_job_close_it_as_terminated()
    {
        var account = await Host.NewAccountAsync("Exp" + Token(), Today.AddYears(-30));
        // Granted today, so the period is far from its end: schedule the termination, then move the period into the past.
        using var board = await Host.AdminAsync();
        Assert.Equal(HttpStatusCode.OK, (await board.PostAsync($"/api/admin/members/{account.Id}/manual-membership", new { paidOn = Date(Today), amount = 10, method = "cash" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await board.PostAsync($"/api/admin/members/{account.Id}/terminate", new { effective = "period_end", reason = "No renueva", sendEmail = true })).StatusCode);
        Assert.Contains(Host.Mails.For(account.Id), m => m.Template == "membership/cancellation-scheduled");

        await Host.WithMembership(async db =>
        {
            var period = await db.Periods.SingleAsync(p => p.AccountId == account.Id);
            period.StartsAt = Now.AddDays(-400);
            period.EndsAt = Now.AddDays(-35);
            await db.SaveChangesAsync();
            return 0;
        });
        await using (var scope = Host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IMembershipJobs>().ExpirePeriodsAsync(Ct);
        }

        var closed = await Host.WithMembership(db => db.Periods.AsNoTracking().SingleAsync(p => p.AccountId == account.Id));
        Assert.Equal((BillingValues.EndTerminated, "No renueva"), (closed.EndCause, closed.EndReason));
        Assert.Equal(1, await Host.OutboxCountAsync(account.Id, nameof(MembershipEnded)));
    }

    // ---- resend welcome ----

    [Fact]
    public async Task Resending_the_welcome_mail_needs_a_payment_and_is_limited_to_once_per_hour()
    {
        var account = await Host.NewAccountAsync("Wel" + Token(), Today.AddYears(-30));
        using var board = await Host.AdminAsync();
        Assert.Equal("not_member", await Code(await board.PostAsync($"/api/admin/members/{account.Id}/resend-welcome")));

        Assert.Equal(HttpStatusCode.OK, (await board.PostAsync($"/api/admin/members/{account.Id}/manual-membership", new { paidOn = Date(Today), amount = 10, method = "cash" })).StatusCode);
        Assert.Empty(Host.Mails.For(account.Id));
        var first = await ApiClient.JsonAsync(await board.PostAsync($"/api/admin/members/{account.Id}/resend-welcome"));
        Assert.True(first.GetProperty("queued").GetBoolean());
        Assert.Single(Host.Mails.For(account.Id), m => m.Template == "membership/welcome");
        var second = await ApiClient.JsonAsync(await board.PostAsync($"/api/admin/members/{account.Id}/resend-welcome"));
        Assert.False(second.GetProperty("queued").GetBoolean());
    }

    // ---- invitation to renew a manual membership ----

    [Fact]
    public async Task The_renewal_checkout_of_a_manual_member_starts_charging_when_the_paid_period_ends()
    {
        var account = await Host.NewAccountAsync("Inv" + Token(), Today.AddYears(-30));
        var end = Now.AddDays(20);
        await Host.AddPeriodAsync(account.Id, end.AddYears(-1), end, BillingValues.CauseManual);
        await using var scope = Host.Services.CreateAsyncScope();
        var checkout = scope.ServiceProvider.GetRequiredService<Ams.Membership.Join.CheckoutService>();
        await scope.ServiceProvider.GetRequiredService<Ams.Membership.Contracts.IMembershipApi>().SetConsentAsync(
            account.Id, account.Id, new ConsentAnswer("data_processing", true, "v1"), Ct);

        var result = await checkout.StartAsync(account.Id, Ct);

        Assert.Equal(Ams.Membership.Join.CheckoutOutcome.Ok, result.Outcome);
        var request = Host.Fake.CheckoutRequestOf(result.SessionId!);
        Assert.NotNull(request?.TrialEnd);
        Assert.Equal(end, request.TrialEnd!.Value, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task An_active_stripe_member_still_cannot_open_another_checkout()
    {
        var (account, _) = await SubscribedMemberAsync();
        await using var scope = Host.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<Ams.Membership.Join.CheckoutService>().StartAsync(account, Ct);
        Assert.Equal(Ams.Membership.Join.CheckoutOutcome.AlreadyMember, result.Outcome);
    }

    // ---- export ----

    [Fact]
    public async Task The_csv_export_lists_the_filtered_members_with_metadata_and_audits_the_columns()
    {
        var token = Token();
        await SeedAsync("ExA" + token, 30);
        await SeedAsync("ExB" + token, 16);
        using var board = await Host.AdminAsync(email: "exporta@example.test");

        var response = await board.PostAsync("/api/admin/members/export", new { format = "csv", columns = new[] { "lastName", "state", "isMinor" }, q = token });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("text/csv", response.Content.Headers.ContentType?.ToString(), StringComparison.Ordinal);
        Assert.Contains("attachment", response.Content.Headers.ContentDisposition?.ToString(), StringComparison.Ordinal);
        var lines = (await response.Content.ReadAsStringAsync()).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains(lines, l => l.StartsWith("# Por: exporta@example.test", StringComparison.Ordinal));
        var table = lines.Where(l => !l.StartsWith('#')).ToArray();
        Assert.Equal("Apellidos;Estado;Menor", table[0]);
        Assert.Equal(["ExA" + token + ";Socio;No", "ExB" + token + ";Socio;Sí"], table[1..]);

        var data = await Host.LastAuditDataAsync("members.exported");
        Assert.Contains("lastName", data, StringComparison.Ordinal);
        Assert.DoesNotContain("ExA" + token, data, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_xlsx_export_has_a_data_sheet_and_a_metadata_sheet()
    {
        var token = Token();
        await SeedAsync("Xl" + token, 30);
        using var board = await Host.AdminAsync();
        var response = await board.PostAsync("/api/admin/members/export", new { format = "xlsx", columns = new[] { "lastName", "memberSince", "origin" }, q = token });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("spreadsheetml", response.Content.Headers.ContentType?.ToString(), StringComparison.Ordinal);

        await using var stream = await response.Content.ReadAsStreamAsync();
        using var workbook = new XLWorkbook(stream);
        var sheet = workbook.Worksheet("Socios");
        Assert.Equal("Apellidos", sheet.Cell(1, 1).GetString());
        Assert.Equal("Xl" + token, sheet.Cell(2, 1).GetString());
        Assert.Equal(XLDataType.DateTime, sheet.Cell(2, 2).DataType);
        Assert.Equal("Stripe", sheet.Cell(2, 3).GetString());
        Assert.Equal(2, sheet.LastRowUsed()!.RowNumber());
        var meta = workbook.Worksheet("Metadatos");
        Assert.Equal("Generado", meta.Cell(1, 1).GetString());
        Assert.Contains(meta.Rows(), r => r.Cell(1).GetString() == "Filas" && r.Cell(2).GetString() == "1");
    }

    [Fact]
    public async Task Sensitive_columns_need_the_flag_and_a_reason_and_are_logged_without_values()
    {
        var token = Token();
        var account = await SeedAsync("Sen" + token, 30);
        await Host.SetMemberAsync(account.Id, m => m.Nif = "11111111H");
        using var board = await Host.AdminAsync();

        var noFlag = await board.PostAsync("/api/admin/members/export", new { format = "csv", columns = new[] { "lastName", "nif" }, q = token });
        Assert.Equal("sensitive_not_allowed", await Code(noFlag));
        var noReason = await board.PostAsync("/api/admin/members/export", new { format = "csv", columns = new[] { "lastName", "nif" }, includeSensitive = true, q = token });
        Assert.Equal("reason_required", await Code(noReason));
        Assert.Equal("column_unknown", await Code(await board.PostAsync("/api/admin/members/export", new { format = "csv", columns = new[] { "password" } })));
        Assert.Equal("format_invalid", await Code(await board.PostAsync("/api/admin/members/export", new { format = "pdf" })));

        var ok = await board.PostAsync("/api/admin/members/export", new { format = "csv", columns = new[] { "lastName", "nif" }, includeSensitive = true, reason = "Declaración anual de socios", q = token });
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Contains("Sen" + token + ";11111111H", await ok.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var exported = await Host.LastAuditDataAsync("members.exported");
        Assert.Contains("nif", exported, StringComparison.Ordinal);
        Assert.DoesNotContain("11111111H", exported, StringComparison.Ordinal);
        var viewed = await Host.LastAuditDataAsync("sensitive.view");
        Assert.Contains("Declaración anual de socios", viewed, StringComparison.Ordinal);
        Assert.DoesNotContain("11111111H", viewed, StringComparison.Ordinal);
    }

    // ---- public list ----

    private PublicList Public => new(Host);

    private sealed class PublicList(AdminMembersHost host)
    {
        public void Invalidate() => host.Services.GetRequiredService<Ams.Membership.PublicList.PublicMembersCache>().Invalidate();

        public async Task<(HttpResponseMessage Response, JsonElement Json)> GetAsync()
        {
            using var client = host.NewClient();
            var response = await client.GetAsync("/api/members/public");
            return (response, await ApiClient.JsonAsync(response));
        }
    }

    [Fact]
    public async Task The_public_list_shows_only_active_14_plus_members_with_consent_and_counts_everyone()
    {
        Public.Invalidate();
        var (_, before) = await Public.GetAsync();
        var token = Token();

        var adult = await SeedAsync("Pub" + token + "B", 30, firstName: "Zoe");
        var fourteen = await SeedAsync("Pub" + token + "A", 14);
        var thirteen = await SeedAsync("Pub" + token + "C", 13);
        var noConsent = await SeedAsync("Pub" + token + "D", 30);
        var revoked = await SeedAsync("Pub" + token + "E", 30);
        var expired = await Host.NewAccountAsync("Pub" + token + "F", Today.AddYears(-30));
        await Host.AddPeriodAsync(expired.Id, Now.AddDays(-500), Now.AddDays(-135), closed: true);
        foreach (var id in new[] { adult.Id, fourteen.Id, thirteen.Id, revoked.Id, expired.Id })
        {
            await Host.GrantPublishDataAsync(id);
        }

        await Host.GrantPublishDataAsync(revoked.Id, granted: false);
        Public.Invalidate();

        var (response, after) = await Public.GetAsync();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("public", response.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
        Assert.Equal(5, after.GetProperty("totalActive").GetInt32() - before.GetProperty("totalActive").GetInt32());
        Assert.Equal(2, after.GetProperty("shown").GetInt32() - before.GetProperty("shown").GetInt32());

        var mine = after.GetProperty("members").EnumerateArray().Where(m => m.GetProperty("lastName").GetString()!.StartsWith("Pub" + token, StringComparison.Ordinal)).ToList();
        Assert.Equal(["Pub" + token + "A", "Pub" + token + "B"], mine.Select(m => m.GetProperty("lastName").GetString()!).ToArray());
        Assert.Equal(["firstName", "lastName", "memberSince", "memberUntil", "wcaId"], mine[0].EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.Equal(JsonValueKind.Null, mine[0].GetProperty("wcaId").ValueKind);
        Assert.Equal(Date(DateOnly.FromDateTime(Now.AddDays(-100).UtcDateTime)).Length, mine[0].GetProperty("memberSince").GetString()!.Length);
        Assert.DoesNotContain("birth", after.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@", mine[0].GetRawText(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_consent_change_and_membership_events_invalidate_the_cache()
    {
        var token = Token();
        var account = await SeedAsync("Cache" + token, 30);
        Public.Invalidate();
        var (_, first) = await Public.GetAsync();
        Assert.DoesNotContain(first.GetProperty("members").EnumerateArray(), m => m.GetProperty("lastName").GetString() == "Cache" + token);

        // Granting the consent through the module API drops the cache.
        await using (var scope = Host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<Ams.Membership.Contracts.IMembershipApi>().SetConsentAsync(account.Id, account.Id, new ConsentAnswer("publish_data", true, "v1"), Ct);
        }

        var (_, second) = await Public.GetAsync();
        Assert.Contains(second.GetProperty("members").EnumerateArray(), m => m.GetProperty("lastName").GetString() == "Cache" + token);

        // A new member written behind the cache's back stays hidden until an event arrives (1 h TTL otherwise).
        var late = await SeedAsync("Late" + token, 30);
        await Host.GrantPublishDataAsync(late.Id);
        var (_, stale) = await Public.GetAsync();
        Assert.DoesNotContain(stale.GetProperty("members").EnumerateArray(), m => m.GetProperty("lastName").GetString() == "Late" + token);

        await using (var scope = Host.Services.CreateAsyncScope())
        {
            foreach (var handler in scope.ServiceProvider.GetServices<IDomainEventHandler<MembershipStarted>>())
            {
                await handler.HandleAsync(new MembershipStarted(Now, late.Id, Now, Now.AddYears(1)), Ct);
            }
        }

        var (_, fresh) = await Public.GetAsync();
        Assert.Contains(fresh.GetProperty("members").EnumerateArray(), m => m.GetProperty("lastName").GetString() == "Late" + token);
    }

    // ---- volume ----

    [Fact]
    public async Task The_member_list_of_5000_members_answers_quickly()
    {
        const int Count = 5000;
        var random = new Random(42);
        var token = Token();
        var ids = Enumerable.Range(0, Count).Select(_ => Guid.CreateVersion7()).ToList();
        try
        {
            await Host.InsertAccountsAsync([.. ids.Select((id, i) => new Ams.Identity.Infrastructure.Account
            {
                Id = id,
                Username = $"pf{token}{i}",
                FirstName = "Nombre" + i,
                LastName = "Volumen" + token + random.Next(1000, 9999),
                BirthDate = Today.AddYears(-random.Next(8, 70)),
                ContactEmail = $"pf{token}{i}@example.test",
                CreatedAt = Now,
            })]);
            await Host.WithMembership(async db =>
            {
                for (var i = 0; i < Count; i++)
                {
                    var active = i % 4 != 0;
                    db.Periods.Add(new MembershipPeriod
                    {
                        Id = Guid.CreateVersion7(),
                        AccountId = ids[i],
                        StartsAt = active ? Now.AddDays(-random.Next(40, 300)) : Now.AddDays(-700),
                        EndsAt = active ? Now.AddDays(random.Next(60, 300)) : Now.AddDays(-335),
                        Cause = i % 5 == 0 ? BillingValues.CauseManual : BillingValues.CauseJoin,
                        ClosedAt = active ? null : Now.AddDays(-335),
                        EndCause = active ? null : BillingValues.EndExpired,
                        CreatedAt = Now,
                    });
                    if (i % 3 == 0)
                    {
                        db.Subscriptions.Add(new Subscription
                        {
                            Id = Guid.CreateVersion7(),
                            AccountId = ids[i],
                            StripeCustomerId = "cus_pf",
                            StripeSubscriptionId = $"sub_pf_{token}_{i}",
                            Status = "active",
                            CreatedAt = Now,
                            UpdatedAt = Now,
                        });
                    }
                }

                await db.SaveChangesAsync();
                return 0;
            });

            using var board = await Host.AdminAsync();
            (await board.GetAsync("/api/admin/members?pageSize=50")).EnsureSuccessStatusCode(); // warm-up (JIT, plans)

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var list = await board.GetAsync("/api/admin/members?pageSize=50&state=member&minor=false&q=" + token);
            var listMs = watch.ElapsedMilliseconds;
            watch.Restart();
            var dashboard = await board.GetAsync("/api/admin/dashboard");
            var dashboardMs = watch.ElapsedMilliseconds;

            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            Assert.True((await ApiClient.JsonAsync(list)).GetProperty("total").GetInt32() > 1000);
            Assert.Equal(HttpStatusCode.OK, dashboard.StatusCode);
            Console.WriteLine($"[M4 volume] 5000 members: list {listMs} ms, dashboard {dashboardMs} ms");
            Assert.True(listMs < 500, $"member list took {listMs} ms");
            Assert.True(dashboardMs < 500, $"dashboard took {dashboardMs} ms");
        }
        finally
        {
            await Host.DeleteAccountsAsync(ids);
        }
    }
}
