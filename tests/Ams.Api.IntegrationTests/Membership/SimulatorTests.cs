using System.Net;
using System.Text.RegularExpressions;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Membership.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Ams.Api.IntegrationTests.Membership;

/// <summary>The dev Stripe simulator (<c>Stripe:Simulator=true</c>): fake Checkout and Customer Portal pages.</summary>
[Collection(ApiTestGroup.Name)]
public sealed partial class SimulatorTests(ApiFixture fixture)
{
    private BillingHost Host => BillingHost.WithSimulator(fixture);

    [GeneratedRegex("name=\"([^\"]+)\" value=\"([^\"]+)\"")]
    private static partial Regex HiddenField();

    /// <summary>A browser-like exchange: GET a page, keep its cookies and form token, POST an action.</summary>
    private sealed class Page(HttpResponseMessage response, string html, string cookies, string field, string token)
    {
        public HttpResponseMessage Response { get; } = response;

        public string Html { get; } = html;

        public string Cookies { get; } = cookies;

        public string Field { get; } = field;

        public string Token { get; } = token;
    }

    private async Task<Page> OpenAsync(string url)
    {
        using var client = Host.NewHttpClient();
        var response = await client.GetAsync(url);
        var html = await response.Content.ReadAsStringAsync();
        var cookies = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? string.Join("; ", values.Select(v => v.Split(';', 2)[0]))
            : string.Empty;
        var match = HiddenField().Match(html);
        return match.Success
            ? new Page(response, html, cookies, match.Groups[1].Value, WebUtility.HtmlDecode(match.Groups[2].Value))
            : new Page(response, html, cookies, string.Empty, string.Empty);
    }

    private async Task<HttpResponseMessage> PostAsync(string url, Page page, string action, bool withToken = true)
    {
        using var client = Host.NewHttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        if (page.Cookies.Length > 0)
        {
            request.Headers.Add("Cookie", page.Cookies);
        }

        var form = new List<KeyValuePair<string, string>> { new("action", action) };
        if (withToken)
        {
            form.Add(new(page.Field, page.Token));
        }

        request.Content = new FormUrlEncodedContent(form);
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task Pages_answer_404_when_the_simulator_is_off()
    {
        var plain = BillingHost.Plain(fixture);
        var account = await plain.NewAccountAsync();
        var session = await plain.StartCheckoutAsync(account);
        using var client = plain.NewHttpClient();
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/dev/stripe/checkout/{session.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/dev/stripe/portal/cus_x")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync($"/api/dev/stripe/checkout/{session.Id}", new FormUrlEncodedContent([new("action", "pay")]))).StatusCode);
    }

    [Fact]
    public async Task The_checkout_page_is_labelled_as_a_simulator_and_offers_the_three_buttons()
    {
        var account = await Host.NewAccountAsync();
        var session = await Host.StartCheckoutAsync(account);
        Assert.Equal($"https://localhost/api/dev/stripe/checkout/{session.Id}", session.Url);

        var page = await OpenAsync($"/api/dev/stripe/checkout/{session.Id}");

        Assert.Equal(HttpStatusCode.OK, page.Response.StatusCode);
        Assert.Equal("text/html; charset=utf-8", page.Response.Content.Headers.ContentType!.ToString());
        Assert.Contains("Simulador de pago", page.Html, StringComparison.Ordinal);
        Assert.Contains("no es Stripe", page.Html, StringComparison.Ordinal);
        Assert.Contains("10,00", page.Html, StringComparison.Ordinal);
        foreach (var label in new[] { "Pagar (tarjeta correcta)", "Pago rechazado", "Cancelar" })
        {
            Assert.Contains(label, page.Html, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("https://", page.Html.Replace("https://localhost", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("no-store", page.Response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await OpenAsync("/api/dev/stripe/checkout/cs_nope")).Response.StatusCode);
    }

    [Fact]
    public async Task Paying_runs_the_webhook_flow_in_process_and_redirects_to_the_success_url()
    {
        var account = await Host.NewAccountAsync();
        var session = await Host.StartCheckoutAsync(account);
        var url = $"/api/dev/stripe/checkout/{session.Id}";
        var page = await OpenAsync(url);

        var response = await PostAsync(url, page, "pay");

        Assert.Equal(HttpStatusCode.SeeOther, response.StatusCode);
        Assert.Equal($"https://localhost/hazte-socio/gracias?session_id={session.Id}", response.Headers.Location!.ToString());
        Assert.Equal("complete", (await Host.Fake.GetCheckoutSessionAsync(session.Id, CancellationToken.None))!.Status);

        var period = await Host.WithDb(db => db.Periods.AsNoTracking().SingleAsync(p => p.AccountId == account));
        Assert.True(period.EndsAt > period.StartsAt.AddMonths(11));
        var payment = await Host.WithDb(db => db.Payments.AsNoTracking().SingleAsync(p => p.AccountId == account));
        Assert.Equal((10m, 0.25m), (payment.AmountGross, payment.StripeFee));
        var member = await Host.WithDb(db => db.Members.AsNoTracking().SingleAsync(m => m.AccountId == account));
        Assert.Null(member.CheckoutSessionId);
        Assert.NotNull(member.StripeCustomerId);
        Assert.Equal(1, await Host.OutboxCountAsync(account, "MembershipStarted"));

        // Opening the page again no longer offers a payment.
        var again = await OpenAsync(url);
        Assert.DoesNotContain("Pagar (tarjeta correcta)", again.Html, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rejected_payment_shows_the_page_again_with_an_error_and_a_cancel_goes_to_the_cancel_url()
    {
        var account = await Host.NewAccountAsync();
        var session = await Host.StartCheckoutAsync(account);
        var url = $"/api/dev/stripe/checkout/{session.Id}";
        var page = await OpenAsync(url);

        var declined = await PostAsync(url, page, "decline");
        Assert.Equal(HttpStatusCode.SeeOther, declined.StatusCode);
        var retry = await OpenAsync(declined.Headers.Location!.ToString());
        Assert.Contains("Pago rechazado (simulado)", retry.Html, StringComparison.Ordinal);
        Assert.Contains("Pagar (tarjeta correcta)", retry.Html, StringComparison.Ordinal);

        var cancel = await PostAsync(url, retry, "cancel");
        Assert.Equal(HttpStatusCode.SeeOther, cancel.StatusCode);
        Assert.Equal("https://localhost/hazte-socio?step=pago", cancel.Headers.Location!.ToString());

        Assert.Equal("open", (await Host.Fake.GetCheckoutSessionAsync(session.Id, CancellationToken.None))!.Status);
        Assert.Empty(await Host.WithDb(db => db.Periods.AsNoTracking().Where(p => p.AccountId == account).ToListAsync()));
    }

    [Fact]
    public async Task A_post_without_the_form_token_is_refused()
    {
        var account = await Host.NewAccountAsync();
        var session = await Host.StartCheckoutAsync(account);
        var url = $"/api/dev/stripe/checkout/{session.Id}";
        var page = await OpenAsync(url);

        var response = await PostAsync(url, page, "pay", withToken: false);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("open", (await Host.Fake.GetCheckoutSessionAsync(session.Id, CancellationToken.None))!.Status);
    }

    [Fact]
    public async Task The_portal_schedules_cancels_reactivates_fails_and_renews_through_the_webhook_processor()
    {
        var account = await Host.NewAccountAsync();
        var session = await Host.StartCheckoutAsync(account);
        var checkoutUrl = $"/api/dev/stripe/checkout/{session.Id}";
        await PostAsync(checkoutUrl, await OpenAsync(checkoutUrl), "pay");
        var customer = (await Host.Fake.GetCheckoutSessionAsync(session.Id, CancellationToken.None))!.CustomerId!;

        var portalUrl = (await Host.Fake.CreatePortalSessionAsync(customer, CancellationToken.None)).Url;
        Assert.Equal($"https://localhost/api/dev/stripe/portal/{customer}", portalUrl);
        var path = new Uri(portalUrl).AbsolutePath;

        var page = await OpenAsync(path);
        Assert.Equal(HttpStatusCode.OK, page.Response.StatusCode);
        foreach (var label in new[] { "Programar baja al final del periodo", "Reactivar", "Simular fallo de renovación", "Simular renovación", "Volver" })
        {
            Assert.Contains(label, page.Html, StringComparison.Ordinal);
        }

        Assert.Contains("/cuenta?tab=socio", page.Html, StringComparison.Ordinal);

        async Task<Subscription> SubAsync() => await Host.WithDb(db => db.Subscriptions.AsNoTracking().SingleAsync(s => s.AccountId == account));

        Assert.Equal(HttpStatusCode.SeeOther, (await PostAsync(path, page, "cancel")).StatusCode);
        Assert.True((await SubAsync()).CancelAtPeriodEnd);

        await PostAsync(path, page, "reactivate");
        Assert.False((await SubAsync()).CancelAtPeriodEnd);

        await PostAsync(path, page, "fail");
        var failed = await SubAsync();
        Assert.Equal("past_due", failed.Status);
        Assert.NotNull(failed.LastPaymentFailedAt);

        await PostAsync(path, page, "renew");
        Assert.Equal("active", (await SubAsync()).Status);
        var periods = await Host.WithDb(db => db.Periods.AsNoTracking().Where(p => p.AccountId == account).OrderBy(p => p.StartsAt).ToListAsync());
        Assert.Equal(2, periods.Count);
        Assert.Equal(BillingValues.CauseRenewal, periods[1].Cause);
        Assert.Equal(1, await Host.OutboxCountAsync(account, "MembershipRenewed"));
    }
}
