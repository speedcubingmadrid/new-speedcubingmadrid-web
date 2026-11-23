using System.Net;
using System.Text;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Membership.Infrastructure;
using Ams.Stripe;
using Microsoft.EntityFrameworkCore;

namespace Ams.Api.IntegrationTests.Membership;

/// <summary>A member cancels (at period end) or reactivates their own subscription: <c>/api/membership/cancel|reactivate</c> and the two new <c>/api/me/membership</c> fields.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class SelfServiceTests(ApiFixture fixture)
{
    private AdminMembersHost Host => AdminMembersHost.Shared(fixture);

    private static async Task<string> Code(HttpResponseMessage response) =>
        (await ApiClient.JsonAsync(response)).GetProperty("code").GetString()!;

    /// <summary>A signed-in member with an open period, a live Stripe subscription (on the fake) and the matching local row.</summary>
    private async Task<(ApiClient Client, Guid AccountId, string SubscriptionId)> StripeMemberAsync(bool cancelling = false, string status = "active")
    {
        var (client, accountId, _) = await Host.SignedInUserAsync();
        var now = DateTimeOffset.UtcNow;
        var end = now.AddDays(300);
        await Host.AddPeriodAsync(accountId, now.AddDays(-65), end);
        var subscriptionId = "sub_self_" + Guid.NewGuid().ToString("N")[..10];
        var customerId = "cus_self_" + Guid.NewGuid().ToString("N")[..10];
        Host.Fake.SetSubscription(new StripeSubscription(
            subscriptionId, customerId, status, cancelling, null, null, null, now.AddDays(-65), end, null, null, "price_test",
            new Dictionary<string, string> { ["kind"] = "membership", ["account_id"] = accountId.ToString() }));
        await Host.WithMembership(async db =>
        {
            db.Subscriptions.Add(new Subscription
            {
                Id = Guid.CreateVersion7(),
                AccountId = accountId,
                StripeCustomerId = customerId,
                StripeSubscriptionId = subscriptionId,
                Status = status,
                CancelAtPeriodEnd = cancelling,
                CurrentPeriodEnd = end,
                CreatedAt = now,
                UpdatedAt = now,
            });
            await db.SaveChangesAsync();
            return 0;
        });
        return (client, accountId, subscriptionId);
    }

    private Task<Subscription> LocalAsync(string subscriptionId) =>
        Host.WithMembership(db => db.Subscriptions.AsNoTracking().SingleAsync(s => s.StripeSubscriptionId == subscriptionId));

    private static async Task<System.Text.Json.JsonElement> MineAsync(ApiClient client) =>
        await ApiClient.JsonAsync(await client.GetAsync("/api/me/membership"));

    private IReadOnlyList<string> Templates(Guid accountId) => [.. Host.Mails.For(accountId).Select(m => m.Template)];

    [Fact]
    public async Task Cancel_schedules_the_end_refreshes_the_row_and_queues_one_mail()
    {
        var (client, accountId, subscriptionId) = await StripeMemberAsync();
        var before = await MineAsync(client);
        Assert.True(before.GetProperty("hasSubscription").GetBoolean());
        Assert.False(before.GetProperty("cancelAtPeriodEnd").GetBoolean());
        Assert.True(before.GetProperty("renewsAutomatically").GetBoolean());

        var response = await client.PostAsync("/api/membership/cancel");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString(), StringComparison.Ordinal);
        var endsAt = (await ApiClient.JsonAsync(response)).GetProperty("endsAt").GetDateTimeOffset();
        Assert.True(endsAt > DateTimeOffset.UtcNow.AddDays(290));
        Assert.True((await LocalAsync(subscriptionId)).CancelAtPeriodEnd);
        Assert.True(Host.Fake.Subscriptions[subscriptionId].CancelAtPeriodEnd);
        Assert.Contains(nameof(IStripeGateway.CancelSubscriptionAsync), Host.Fake.Calls);

        var after = await MineAsync(client);
        Assert.True(after.GetProperty("cancelAtPeriodEnd").GetBoolean());
        Assert.True(after.GetProperty("hasSubscription").GetBoolean());
        Assert.False(after.GetProperty("renewsAutomatically").GetBoolean());
        Assert.True(after.GetProperty("isMember").GetBoolean());

        Assert.Equal(["membership/cancellation-scheduled"], Templates(accountId));
        var audit = await Host.AuditAsync(accountId.ToString());
        Assert.Contains(audit, a => a.Action == "membership.self_cancel_scheduled");
    }

    [Fact]
    public async Task The_real_webhook_that_follows_sends_no_second_mail()
    {
        var (client, accountId, subscriptionId) = await StripeMemberAsync();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/membership/cancel")).StatusCode);

        var json = Host.Fake.BuildEvent("evt_it_" + Guid.NewGuid().ToString("N"), "customer.subscription.updated", "subscription", subscriptionId);
        using var http = Host.NewClient();
        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        content.Headers.Add("Stripe-Signature", Host.Fake.SignWebhook(json));
        var webhook = await http.SendAsync(HttpMethod.Post, "/webhooks/stripe", csrf: false, content: content);
        Assert.Equal(HttpStatusCode.OK, webhook.StatusCode);

        Assert.Single(Templates(accountId));
    }

    [Fact]
    public async Task Cancel_twice_is_a_conflict()
    {
        var (client, _, _) = await StripeMemberAsync();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/membership/cancel")).StatusCode);

        var again = await client.PostAsync("/api/membership/cancel");

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("already_cancelling", await Code(again));
    }

    [Fact]
    public async Task Reactivate_undoes_the_scheduled_end_and_queues_the_mail()
    {
        var (client, accountId, subscriptionId) = await StripeMemberAsync(cancelling: true);

        var response = await client.PostAsync("/api/membership/reactivate");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((await ApiClient.JsonAsync(response)).GetProperty("renewsAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddDays(290));
        Assert.False((await LocalAsync(subscriptionId)).CancelAtPeriodEnd);
        Assert.False(Host.Fake.Subscriptions[subscriptionId].CancelAtPeriodEnd);
        Assert.Equal(["membership/reactivated"], Templates(accountId));
        var mine = await MineAsync(client);
        Assert.False(mine.GetProperty("cancelAtPeriodEnd").GetBoolean());
        Assert.True(mine.GetProperty("renewsAutomatically").GetBoolean());

        var again = await client.PostAsync("/api/membership/reactivate");
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("not_cancelling", await Code(again));
    }

    [Fact]
    public async Task Cancel_then_reactivate_round_trips()
    {
        var (client, accountId, subscriptionId) = await StripeMemberAsync();
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/membership/cancel")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync("/api/membership/reactivate")).StatusCode);
        Assert.False((await LocalAsync(subscriptionId)).CancelAtPeriodEnd);
        Assert.Equal(["membership/cancellation-scheduled", "membership/reactivated"], Templates(accountId));
    }

    [Fact]
    public async Task Reactivate_without_a_scheduled_end_is_a_conflict()
    {
        var (client, _, _) = await StripeMemberAsync();

        var response = await client.PostAsync("/api/membership/reactivate");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("not_cancelling", await Code(response));
    }

    [Fact]
    public async Task A_manual_member_without_a_subscription_gets_no_subscription()
    {
        var (client, accountId, _) = await Host.SignedInUserAsync();
        await Host.AddPeriodAsync(accountId, DateTimeOffset.UtcNow.AddDays(-5), DateTimeOffset.UtcNow.AddDays(360), "manual");
        var mine = await MineAsync(client);
        Assert.False(mine.GetProperty("hasSubscription").GetBoolean());
        Assert.False(mine.GetProperty("cancelAtPeriodEnd").GetBoolean());

        var cancel = await client.PostAsync("/api/membership/cancel");
        Assert.Equal(HttpStatusCode.Conflict, cancel.StatusCode);
        Assert.Equal("no_subscription", await Code(cancel));
        Assert.Equal("not_cancelling", await Code(await client.PostAsync("/api/membership/reactivate")));
    }

    [Fact]
    public async Task A_cancelled_subscription_counts_as_none()
    {
        var (client, _, _) = await StripeMemberAsync(status: "canceled");
        Assert.False((await MineAsync(client)).GetProperty("hasSubscription").GetBoolean());
        Assert.Equal("no_subscription", await Code(await client.PostAsync("/api/membership/cancel")));
    }

    [Fact]
    public async Task Anonymous_callers_get_401_and_a_missing_csrf_token_is_refused()
    {
        using var anonymous = Host.NewClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/membership/cancel", csrf: false)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsync("/api/membership/reactivate", csrf: false)).StatusCode);

        var (client, _, subscriptionId) = await StripeMemberAsync();
        var noCsrf = await client.PostAsync("/api/membership/cancel", csrf: false);
        Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);
        Assert.False((await LocalAsync(subscriptionId)).CancelAtPeriodEnd);
    }

    [Fact]
    public async Task A_payment_provider_failure_answers_502_and_changes_nothing()
    {
        var (client, accountId, subscriptionId) = await StripeMemberAsync();
        Host.Fake.FailWith = new StripeGatewayException("boom");
        try
        {
            var response = await client.PostAsync("/api/membership/cancel");
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            Assert.Equal("payment_provider_unavailable", await Code(response));
        }
        finally
        {
            Host.Fake.FailWith = null;
        }

        Assert.False((await LocalAsync(subscriptionId)).CancelAtPeriodEnd);
        Assert.Empty(Templates(accountId));
    }
}
