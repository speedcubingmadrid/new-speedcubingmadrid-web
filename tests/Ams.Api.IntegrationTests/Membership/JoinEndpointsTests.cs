using System.Globalization;
using System.Net;
using System.Text.Json;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Stripe;

namespace Ams.Api.IntegrationTests.Membership;

/// <summary>M3.4: join, checkout resume, session status, <c>/api/me/membership</c> and the portal, on a fake Stripe gateway.</summary>
[Collection(ApiTestGroup.Name)]
public class JoinEndpointsTests(ApiFixture fixture)
{
    private JoinHost Host => JoinHost.Shared(fixture);

    private static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string Adult => Date(Today.AddYears(-30));

    private static string Teen => Date(Today.AddYears(-16));

    private static string Under14 => Date(Today.AddYears(-13).AddDays(-30));

    private static object Guardian => new { fullName = "Marta Gómez Ruiz", nif = "12345678Z", email = "marta@example.test", phone = "600123456" };

    private static object[] Consents(bool dataProcessing = true) =>
    [
        new { type = "data_processing", granted = dataProcessing, textVersion = "v1" },
        new { type = "telegram", granted = false, textVersion = "v1" },
        new { type = "photos", granted = false, textVersion = "v1" },
        new { type = "publish_data", granted = false, textVersion = "v1" },
        new { type = "newsletter", granted = true, textVersion = "v1" },
    ];

    private static async Task<object> AnonymousBody(ApiClient client, string email, string birthDate, object? guardian = null, object[]? consents = null, string? altcha = null) => new
    {
        firstName = "Ana",
        lastName = "Pérez",
        email,
        password = AuthHost.Password,
        birthDate,
        nif = "12345678Z",
        guardian,
        consents = consents ?? Consents(),
        altcha = altcha ?? await client.SolveAltchaAsync(),
    };

    private static async Task<string> Code(HttpResponseMessage response) =>
        (await ApiClient.JsonAsync(response)).GetProperty("code").GetString()!;

    private async Task<(ApiClient Client, Guid AccountId, string SessionId)> JoinedAnonymousAsync(string? birthDate = null, object? guardian = null)
    {
        var client = Host.NewClient();
        var response = await client.PostAsync("/api/membership/join", await AnonymousBody(client, AuthHost.NewEmail(), birthDate ?? Adult, guardian));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await ApiClient.JsonAsync(response);
        await client.RefreshCsrfAsync();
        return (client, await JoinHost.AccountIdAsync(client), json.GetProperty("sessionId").GetString()!);
    }

    private static async Task<JsonElement> MyMembership(ApiClient client)
    {
        var response = await client.GetAsync("/api/me/membership");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        return await ApiClient.JsonAsync(response);
    }

    [Fact]
    public async Task Anonymous_join_creates_the_account_signs_in_and_opens_a_checkout()
    {
        using var client = Host.NewClient();
        var email = AuthHost.NewEmail();

        var response = await client.PostAsync("/api/membership/join", await AnonymousBody(client, email, Adult, guardian: Guardian));
        var json = await ApiClient.JsonAsync(response);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.NotEmpty(client.LastSetCookies); // session cookie (D-023)
        var sessionId = json.GetProperty("sessionId").GetString()!;
        Assert.StartsWith("cs_", sessionId, StringComparison.Ordinal);
        Assert.Contains(sessionId, json.GetProperty("checkoutUrl").GetString(), StringComparison.Ordinal);

        var accountId = await JoinHost.AccountIdAsync(client); // the cookie works
        var request = Host.Fake.CheckoutRequests.Last();
        Assert.Equal(accountId.ToString(), request.ClientReferenceId);
        Assert.Equal("membership", request.Metadata["kind"]);
        Assert.Equal(accountId.ToString(), request.Metadata["account_id"]);
        Assert.Equal("https://localhost/hazte-socio/gracias?session_id={CHECKOUT_SESSION_ID}", request.SuccessUrl);
        Assert.Equal("https://localhost/hazte-socio?step=pago", request.CancelUrl);

        var customer = Host.Stripe.Customers[^1];
        Assert.Equal(customer.Id, request.CustomerId);
        Assert.Equal(email, customer.Request.Email); // adult: the account e-mail
        Assert.Equal(accountId.ToString(), customer.Request.Metadata["account_id"]);

        var member = await Host.MemberAsync(accountId);
        Assert.Equal(sessionId, member!.CheckoutSessionId);
        Assert.Equal(customer.Id, member.StripeCustomerId);
        Assert.NotNull(member.CheckoutStartedAt);

        var profile = await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"));
        Assert.Equal(Adult, profile.GetProperty("birthDate").GetString());
        Assert.True(profile.GetProperty("profileComplete").GetBoolean());
        Assert.Equal("payment_started", (await MyMembership(client)).GetProperty("state").GetString());
    }

    [Fact]
    public async Task A_16_year_old_pays_with_the_guardian_as_stripe_customer()
    {
        var (_, _, _) = await JoinedAnonymousAsync(Teen, Guardian);

        var customer = Host.Stripe.Customers[^1];
        Assert.Equal("marta@example.test", customer.Request.Email);
        Assert.Equal("Marta Gómez Ruiz", customer.Request.Name);
    }

    [Fact]
    public async Task Under_14_consents_are_recorded_as_the_guardians()
    {
        var (client, _, _) = await JoinedAnonymousAsync(Under14, Guardian);

        var consents = await ApiClient.JsonAsync(await client.GetAsync("/api/me/consents"));
        var dataProcessing = consents.EnumerateArray().First(c => c.GetProperty("type").GetString() == "data_processing");
        Assert.True(dataProcessing.GetProperty("granted").GetBoolean());
        Assert.True(dataProcessing.GetProperty("givenByGuardian").GetBoolean());
    }

    [Fact]
    public async Task Existing_email_answers_409_account_exists_and_writes_nothing()
    {
        var (_, _, email) = await Host.SignedInUserAsync();
        var checkoutsBefore = Host.Fake.CheckoutRequests.Count;
        var customersBefore = Host.Stripe.Customers.Count;
        using var client = Host.NewClient();

        var response = await client.PostAsync("/api/membership/join", await AnonymousBody(client, email, Adult));

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("account_exists", await Code(response));
        Assert.Empty(client.LastSetCookies);
        Assert.Equal(checkoutsBefore, Host.Fake.CheckoutRequests.Count);
        Assert.Equal(customersBefore, Host.Stripe.Customers.Count);
        using var owner = Host.NewClient();
        await owner.SignInAsync(email);
        var profile = await ApiClient.JsonAsync(await owner.GetAsync("/api/me/profile"));
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("birthDate").ValueKind);
    }

    [Fact]
    public async Task Anonymous_join_requires_altcha()
    {
        using var client = Host.NewClient();
        var body = new { firstName = "Ana", lastName = "Pérez", email = AuthHost.NewEmail(), password = AuthHost.Password, birthDate = Adult, nif = "12345678Z", consents = Consents() };

        var response = await client.PostAsync("/api/membership/join", body);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("altcha_invalid", await Code(response));
    }

    [Fact]
    public async Task Invalid_data_is_a_validation_problem_with_codes_and_nothing_is_created()
    {
        using var client = Host.NewClient();
        var email = AuthHost.NewEmail();

        var response = await client.PostAsync("/api/membership/join", await AnonymousBody(client, email, Teen, guardian: null, consents: Consents(dataProcessing: false)));
        var errors = (await ApiClient.JsonAsync(response)).GetProperty("errors");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("guardian_data_required", errors.GetProperty("guardian")[0].GetString());
        Assert.Equal("data_processing_required", errors.GetProperty("consents")[0].GetString());
        using var again = Host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await again.LoginAsync(email, AuthHost.Password)).StatusCode); // no account
    }

    [Fact]
    public async Task Join_is_rate_limited_per_ip()
    {
        using var limited = JoinHost.WithLimit(fixture, 1);
        limited.Fake.FailWith = new StripeGatewayException("not used"); // its fake would reuse ids of the shared host; the limit is what is tested
        using var client = limited.NewClient();

        var first = await client.PostAsync("/api/membership/join", await AnonymousBody(client, AuthHost.NewEmail(), Adult));
        using var second_client = limited.NewClient();
        var second = await second_client.PostAsync("/api/membership/join", await AnonymousBody(second_client, AuthHost.NewEmail(), Adult));

        Assert.Equal(HttpStatusCode.BadGateway, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
    }

    [Fact]
    public async Task Signed_in_user_fills_the_missing_data_and_gets_a_checkout()
    {
        var (client, accountId, email) = await Host.SignedInUserAsync();
        using var _ = client;

        var response = await client.PostAsync("/api/membership/join", new { birthDate = Teen, guardian = Guardian, consents = Consents() });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var profile = await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"));
        Assert.Equal(Teen, profile.GetProperty("birthDate").GetString());
        Assert.Equal("Marta Gómez Ruiz", profile.GetProperty("guardian").GetProperty("fullName").GetString());
        Assert.True(profile.GetProperty("profileComplete").GetBoolean());
        Assert.Equal("marta@example.test", Host.Stripe.Customers[^1].Request.Email);
        Assert.Equal(accountId.ToString(), Host.Fake.CheckoutRequests.Last().ClientReferenceId);
        Assert.NotEqual(string.Empty, email);
    }

    [Fact]
    public async Task Signed_in_join_keeps_the_locked_birth_date()
    {
        var (client, _, _) = await Host.SignedInUserAsync();
        using var _ = client;
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/membership/join", new { birthDate = Adult, nif = "12345678Z", consents = Consents() })).StatusCode);

        // A second attempt with another date (and no guardian) is not an error: the stored date wins.
        var response = await client.PostAsync("/api/membership/join", new { birthDate = Teen, consents = Consents() });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var profile = await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"));
        Assert.Equal(Adult, profile.GetProperty("birthDate").GetString());
    }

    [Fact]
    public async Task Signed_in_join_requires_csrf_and_data_processing()
    {
        var (client, _, _) = await Host.SignedInUserAsync();
        using var _ = client;

        var noCsrf = await client.SendAsync(HttpMethod.Post, "/api/membership/join", new { birthDate = Adult, nif = "12345678Z", consents = Consents() }, csrf: false);
        var noConsent = await client.PostAsync("/api/membership/join", new { birthDate = Adult, nif = "12345678Z", consents = Consents(dataProcessing: false) });

        Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, noConsent.StatusCode);
    }


    [Fact]
    public async Task Signed_in_join_with_only_consents_uses_the_stored_data()
    {
        var (client, _, _) = await Host.SignedInUserAsync();
        using var _ = client;
        await client.PutAsync("/api/me/profile", new { birthDate = Adult, nif = "12345678Z" });

        var response = await client.PostAsync("/api/membership/join", new { consents = Consents() });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Signed_in_join_with_only_consents_and_missing_stored_data_is_a_validation_problem()
    {
        var (client, _, _) = await Host.SignedInUserAsync();
        using var _ = client;

        var response = await client.PostAsync("/api/membership/join", new { consents = Consents() });
        var errors = (await ApiClient.JsonAsync(response)).GetProperty("errors");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("birth_date_required", errors.GetProperty("birthDate")[0].GetString());
    }

    [Fact]
    public async Task Stale_consent_text_version_is_rejected()
    {
        var (client, _, _) = await Host.SignedInUserAsync();
        using var _ = client;
        var stale = new object[] { new { type = "data_processing", granted = true, textVersion = "v0" } };

        var response = await client.PostAsync("/api/membership/join", new { birthDate = Adult, nif = "12345678Z", consents = stale });
        var errors = (await ApiClient.JsonAsync(response)).GetProperty("errors");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("text_version_stale", errors.GetProperty("consents")[0].GetString());
    }
    [Fact]
    public async Task Member_cannot_join_again()
    {
        var (client, accountId, _) = await Host.SignedInUserAsync();
        using var _ = client;
        await Host.AddPeriodAsync(accountId, DateTimeOffset.UtcNow.AddMonths(-1));
        var checkoutsBefore = Host.Fake.CheckoutRequests.Count;

        var join = await client.PostAsync("/api/membership/join", new { birthDate = Adult, nif = "12345678Z", consents = Consents() });
        var checkout = await client.PostAsync("/api/membership/checkout");

        Assert.Equal(HttpStatusCode.Conflict, join.StatusCode);
        Assert.Equal("already_member", await Code(join));
        Assert.Equal(HttpStatusCode.Conflict, checkout.StatusCode);
        Assert.Equal("already_member", await Code(checkout));
        Assert.Equal(checkoutsBefore, Host.Fake.CheckoutRequests.Count);
        var profile = await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"));
        Assert.Equal(JsonValueKind.Null, profile.GetProperty("birthDate").ValueKind); // nothing was written
    }

    [Fact]
    public async Task Stripe_failure_is_a_502_and_the_profile_stays_so_the_member_can_resume()
    {
        var (client, accountId, _) = await Host.SignedInUserAsync();
        using var _ = client;
        Host.Fake.FailWith = new StripeGatewayException("boom");
        try
        {
            var failed = await client.PostAsync("/api/membership/join", new { birthDate = Adult, nif = "12345678Z", consents = Consents() });

            Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
            Assert.Equal("payment_provider_unavailable", await Code(failed));
        }
        finally
        {
            Host.Fake.FailWith = null;
        }

        var profile = await ApiClient.JsonAsync(await client.GetAsync("/api/me/profile"));
        Assert.True(profile.GetProperty("profileComplete").GetBoolean());
        var resumed = await client.PostAsync("/api/membership/checkout");
        Assert.Equal(HttpStatusCode.OK, resumed.StatusCode);
        Assert.NotNull((await Host.MemberAsync(accountId))!.CheckoutSessionId);
    }

    [Fact]
    public async Task Checkout_resume_reuses_an_open_session_and_creates_a_new_one_when_it_expired()
    {
        var (client, _, sessionId) = await JoinedAnonymousAsync();
        using var _ = client;
        var requests = Host.Fake.CheckoutRequests.Count;

        var again = await ApiClient.JsonAsync(await client.PostAsync("/api/membership/checkout"));

        Assert.Equal(sessionId, again.GetProperty("sessionId").GetString());
        Assert.Equal(requests, Host.Fake.CheckoutRequests.Count);

        Host.Fake.ExpireCheckout(sessionId);
        var renewed = await ApiClient.JsonAsync(await client.PostAsync("/api/membership/checkout"));

        Assert.NotEqual(sessionId, renewed.GetProperty("sessionId").GetString());
        Assert.Equal(requests + 1, Host.Fake.CheckoutRequests.Count);
        Assert.Equal(renewed.GetProperty("sessionId").GetString(), (await Host.MemberAsync(await JoinHost.AccountIdAsync(client)))!.CheckoutSessionId);
        Assert.Single(Host.Stripe.Customers, c => c.Request.Metadata["account_id"] == Host.Fake.CheckoutRequests.Last().ClientReferenceId); // customer reused
    }

    [Fact]
    public async Task Checkout_needs_a_complete_profile()
    {
        var (client, _, _) = await Host.SignedInUserAsync();
        using var _ = client;

        var response = await client.PostAsync("/api/membership/checkout");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("profile_incomplete", await Code(response));
    }

    [Fact]
    public async Task Session_status_follows_the_checkout_and_the_period()
    {
        var (client, accountId, sessionId) = await JoinedAnonymousAsync();
        using var _ = client;

        Assert.Equal("open", await StatusOf(client, sessionId));

        Host.Fake.CompleteCheckout(sessionId);
        Assert.Equal("processing", await StatusOf(client, sessionId));

        await Host.AddPeriodAsync(accountId, DateTimeOffset.UtcNow);
        Assert.Equal("member", await StatusOf(client, sessionId));
    }

    [Fact]
    public async Task Session_status_of_an_expired_session()
    {
        var (client, _, sessionId) = await JoinedAnonymousAsync();
        using var _ = client;
        Host.Fake.ExpireCheckout(sessionId);

        Assert.Equal("expired", await StatusOf(client, sessionId));
    }

    [Fact]
    public async Task Session_status_hides_other_accounts_and_unknown_sessions()
    {
        var (_, _, otherSession) = await JoinedAnonymousAsync();
        var (client, _, _) = await Host.SignedInUserAsync();
        using var _ = client;

        var foreign = await client.GetAsync("/api/membership/session-status?session_id=" + otherSession);
        var unknown = await client.GetAsync("/api/membership/session-status?session_id=cs_test_999999");
        var malformed = await client.GetAsync("/api/membership/session-status?session_id=nope");
        using var anonymous = Host.NewClient();
        var signedOut = await anonymous.GetAsync("/api/membership/session-status?session_id=" + otherSession);

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal("not_found", await Code(foreign));
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
    }

    private static async Task<string> StatusOf(ApiClient client, string sessionId)
    {
        var response = await client.GetAsync("/api/membership/session-status?session_id=" + sessionId);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await ApiClient.JsonAsync(response)).GetProperty("status").GetString()!;
    }

    [Fact]
    public async Task My_membership_for_a_registered_account_can_resume_payment_only_with_a_complete_profile()
    {
        var (client, _, _) = await Host.SignedInUserAsync();
        using var _ = client;

        var fresh = await MyMembership(client);
        Assert.Equal("registered", fresh.GetProperty("state").GetString());
        Assert.False(fresh.GetProperty("isMember").GetBoolean());
        Assert.False(fresh.GetProperty("canResumePayment").GetBoolean());
        Assert.False(fresh.GetProperty("canManagePayment").GetBoolean());
        Assert.Equal(JsonValueKind.Null, fresh.GetProperty("currentPeriod").ValueKind);
        Assert.Equal(JsonValueKind.Null, fresh.GetProperty("historicalSince").ValueKind);
        Assert.Equal(0, fresh.GetProperty("payments").GetArrayLength());

        await client.PostAsync("/api/membership/join", new { birthDate = Adult, nif = "12345678Z", consents = Consents() });
        Host.Fake.FailWith = null;
        var started = await MyMembership(client);
        Assert.Equal("payment_started", started.GetProperty("state").GetString());
        Assert.True(started.GetProperty("canResumePayment").GetBoolean());
        Assert.True(started.GetProperty("canManagePayment").GetBoolean());
    }

    [Fact]
    public async Task My_membership_for_a_member_shows_period_renewal_and_payments_newest_first()
    {
        var (client, accountId, _) = await Host.SignedInUserAsync();
        using var _ = client;
        var start = DateTimeOffset.UtcNow.AddMonths(-2);
        await Host.AddPeriodAsync(accountId, start);
        await Host.AddSubscriptionAsync(accountId, "active", cancelAtPeriodEnd: false);
        await Host.AddPaymentAsync(accountId, start.AddYears(-1), BillingValuesPaid);
        await Host.AddPaymentAsync(accountId, start, "partially_refunded", refunded: 4m);

        var json = await MyMembership(client);

        Assert.Equal("member", json.GetProperty("state").GetString());
        Assert.True(json.GetProperty("isMember").GetBoolean());
        Assert.True(json.GetProperty("renewsAutomatically").GetBoolean());
        Assert.False(json.GetProperty("canResumePayment").GetBoolean());
        Assert.Equal(start.AddYears(1).ToUnixTimeSeconds(), json.GetProperty("currentPeriod").GetProperty("endsAt").GetDateTimeOffset().ToUnixTimeSeconds());
        Assert.False(string.IsNullOrEmpty(json.GetProperty("historicalSince").GetString()));
        var payments = json.GetProperty("payments");
        Assert.Equal(2, payments.GetArrayLength());
        Assert.Equal("partially_refunded", payments[0].GetProperty("status").GetString());
        Assert.Equal(4m, payments[0].GetProperty("refundedAmount").GetDecimal());
        Assert.Equal(10m, payments[0].GetProperty("amount").GetDecimal());
        Assert.Equal("eur", payments[0].GetProperty("currency").GetString());
        Assert.Equal("https://pay.stripe.test/receipts/x", payments[1].GetProperty("receiptUrl").GetString());
    }

    private const string BillingValuesPaid = "paid";

    [Fact]
    public async Task My_membership_reports_scheduled_cancellation_without_renewal()
    {
        var (client, accountId, _) = await Host.SignedInUserAsync();
        using var _ = client;
        await Host.AddPeriodAsync(accountId, DateTimeOffset.UtcNow.AddMonths(-1));
        await Host.AddSubscriptionAsync(accountId, "active", cancelAtPeriodEnd: true);

        var json = await MyMembership(client);

        Assert.Equal("scheduled_cancellation", json.GetProperty("state").GetString());
        Assert.True(json.GetProperty("isMember").GetBoolean());
        Assert.False(json.GetProperty("renewsAutomatically").GetBoolean());
    }

    [Fact]
    public async Task My_membership_reports_expired_and_payment_pending()
    {
        var (expiredClient, expiredId, _) = await Host.SignedInUserAsync();
        using var _ = expiredClient;
        await Host.AddPeriodAsync(expiredId, DateTimeOffset.UtcNow.AddYears(-2), DateTimeOffset.UtcNow.AddYears(-1));
        var (pendingClient, pendingId, _) = await Host.SignedInUserAsync();
        using var __ = pendingClient;
        await Host.AddPeriodAsync(pendingId, DateTimeOffset.UtcNow.AddMonths(-1));
        await Host.AddSubscriptionAsync(pendingId, "past_due", cancelAtPeriodEnd: false);

        var expired = await MyMembership(expiredClient);
        var pending = await MyMembership(pendingClient);

        Assert.Equal("expired", expired.GetProperty("state").GetString());
        Assert.False(expired.GetProperty("isMember").GetBoolean());
        Assert.Equal(JsonValueKind.Null, expired.GetProperty("currentPeriod").ValueKind);
        Assert.Equal("payment_pending", pending.GetProperty("state").GetString());
        Assert.True(pending.GetProperty("isMember").GetBoolean());
        Assert.False(pending.GetProperty("renewsAutomatically").GetBoolean());
    }

    [Fact]
    public async Task My_membership_requires_a_session()
    {
        using var anonymous = Host.NewClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/me/membership")).StatusCode);
    }

    [Fact]
    public async Task Portal_needs_a_stripe_customer_and_returns_the_portal_url()
    {
        var (client, _, _) = await Host.SignedInUserAsync();
        using var _ = client;

        var none = await client.PostAsync("/api/membership/portal");
        Assert.Equal(HttpStatusCode.Conflict, none.StatusCode);
        Assert.Equal("no_customer", await Code(none));

        await client.PostAsync("/api/membership/join", new { birthDate = Adult, nif = "12345678Z", consents = Consents() });
        var portal = await client.PostAsync("/api/membership/portal");

        Assert.Equal(HttpStatusCode.OK, portal.StatusCode);
        var url = (await ApiClient.JsonAsync(portal)).GetProperty("url").GetString();
        Assert.Contains(Host.Stripe.Customers[^1].Id, url, StringComparison.Ordinal);
        var noCsrf = await client.SendAsync(HttpMethod.Post, "/api/membership/portal", new { }, csrf: false);
        Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);
    }
}
