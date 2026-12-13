using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Api.IntegrationTests.Membership;
using Ams.Identity.Contracts;
using Ams.Membership.Contracts;
using Ams.Membership.Infrastructure;
using Ams.Membership.Status;
using Ams.Messaging.Contracts;
using Ams.Stripe;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;

namespace Ams.Api.IntegrationTests.StripeLive;

/// <summary>
/// A test that talks to the real Stripe API in test mode. Skipped unless <c>STRIPE_TEST_SECRET_KEY</c> holds a test key, so
/// CI and a plain <c>dotnet test</c> never reach Stripe. How to run it: <c>docs/technical/stripe.md</c>.
/// </summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class StripeLiveFactAttribute : FactAttribute
{
    public StripeLiveFactAttribute()
    {
        if (StripeLive.TestKey is null)
        {
            Skip = "Set STRIPE_TEST_SECRET_KEY (sk_test_... or rk_test_...) to run against Stripe test mode.";
        }
    }
}

internal static class StripeLive
{
    /// <summary>The key, only when it is a test-mode one: a live key is treated as missing.</summary>
    public static string? TestKey
    {
        get
        {
            var key = Environment.GetEnvironmentVariable("STRIPE_TEST_SECRET_KEY")?.Trim();
            return key is not null && (key.StartsWith("sk_test_", StringComparison.Ordinal) || key.StartsWith("rk_test_", StringComparison.Ordinal)) ? key : null;
        }
    }
}

/// <summary>Raw JSON calls to Stripe (test clocks, events), so payloads are exactly what Stripe sends.</summary>
internal sealed class StripeRaw : IDisposable
{
    private readonly HttpClient _http = new() { BaseAddress = new Uri("https://api.stripe.com/v1/") };

    public StripeRaw()
    {
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", StripeLive.TestKey);
        _http.DefaultRequestHeaders.Add("Stripe-Version", StripeApiVersion.Expected);
    }

    public Task<JsonElement> GetAsync(string path) => SendAsync(HttpMethod.Get, path, []);

    public Task<JsonElement> PostAsync(string path, params (string Key, string Value)[] form) => SendAsync(HttpMethod.Post, path, form);

    public Task<JsonElement> DeleteAsync(string path) => SendAsync(HttpMethod.Delete, path, []);

    private async Task<JsonElement> SendAsync(HttpMethod method, string path, (string Key, string Value)[] form)
    {
        using var request = new HttpRequestMessage(method, path);
        if (method == HttpMethod.Post)
        {
            request.Content = new FormUrlEncodedContent(form.Select(f => KeyValuePair.Create(f.Key, f.Value)));
        }

        using var response = await _http.SendAsync(request);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (!response.IsSuccessStatusCode)
        {
            var error = json.RootElement.GetProperty("error");
            throw new InvalidOperationException($"Stripe {method} {path}: {(int)response.StatusCode} {(error.TryGetProperty("message", out var m) ? m.GetString() : null)}");
        }

        return json.RootElement.Clone();
    }

    public void Dispose() => _http.Dispose();
}

/// <summary>
/// One member on one Stripe test clock, and an API host whose own clock follows it. Events are not pushed by Stripe (there is
/// no public URL): they are read from <c>/v1/events</c>, signed with a local secret and posted to <c>/webhooks/stripe</c>, so
/// the bodies are the real ones and the handlers re-read every object from Stripe.
/// </summary>
internal sealed class StripeLiveHost : IAsyncDisposable
{
    private const string WebhookSecret = "whsec_local_harness";

    /// <summary>The events the webhook destination is subscribed to (<c>docs/technical/stripe.md</c>).</summary>
    private static readonly string[] EventTypes =
    [
        "checkout.session.completed", "checkout.session.expired", "invoice.paid", "invoice.payment_failed",
        "customer.subscription.updated", "customer.subscription.deleted", "charge.refunded",
    ];

    private readonly WebApplicationFactory<Program> _factory;
    private readonly HashSet<string> _delivered = [];

    private StripeLiveHost(ApiFixture fixture, DateTimeOffset start)
    {
        Clock = new FakeTimeProvider(start);
        _factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("Stripe:SecretKey", StripeLive.TestKey);
            builder.UseSetting("Stripe:WebhookSecret", WebhookSecret);
            builder.UseSetting("Stripe:Simulator", "false");
            builder.ConfigureServices(services =>
            {
                services.RemoveOutboxDispatcher();
                services.AddSingleton<TimeProvider>(Clock);
                services.RemoveAll<IEmailService>();
                services.AddSingleton<IEmailService>(Mails);
            });
        });
    }

    public FakeTimeProvider Clock { get; }

    public RecordingEmailService Mails { get; } = new();

    public StripeRaw Stripe { get; } = new();

    public string ClockId { get; private set; } = string.Empty;

    public string CustomerId { get; private set; } = string.Empty;

    public Guid AccountId { get; private set; }

    public string SubscriptionId { get; private set; } = string.Empty;

    /// <summary>Events already posted, oldest first (to replay them).</summary>
    public List<string> Posted { get; } = [];

    /// <summary>A new account and a customer on a fresh test clock that pays with <paramref name="paymentMethod"/>.</summary>
    public static async Task<StripeLiveHost> StartAsync(ApiFixture fixture, string paymentMethod = "pm_card_visa")
    {
        var start = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var host = new StripeLiveHost(fixture, start);
        try
        {
            await using (var scope = host._factory.Services.CreateAsyncScope())
            {
                var result = await scope.ServiceProvider.GetRequiredService<IIdentityApi>().RegisterAsync(
                    new RegisterAccountRequest("Persona", "Prueba", AuthHost.NewEmail(), AuthHost.Password), signIn: false);
                host.AccountId = result.AccountId!.Value;
            }

            var clock = await host.Stripe.PostAsync("test_helpers/test_clocks",
                ("frozen_time", start.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)), ("name", "AMS StripeLive harness"));
            host.ClockId = clock.GetProperty("id").GetString()!;
            var customer = await host.Stripe.PostAsync("customers",
                ("test_clock", host.ClockId), ("name", "Persona Prueba"), ("email", "persona.prueba@example.test"),
                ("payment_method", paymentMethod), ("invoice_settings[default_payment_method]", paymentMethod),
                ("metadata[account_id]", host.AccountId.ToString()));
            host.CustomerId = customer.GetProperty("id").GetString()!;
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>Creates the membership subscription like our Checkout does: price by lookup key and the same metadata.</summary>
    public async Task SubscribeAsync(params (string Key, string Value)[] extra)
    {
        var prices = await Stripe.GetAsync("prices?active=true&lookup_keys[]=" + StripeOptions.DefaultPriceLookupKey);
        var price = prices.GetProperty("data").EnumerateArray().Single().GetProperty("id").GetString()!;
        var subscription = await Stripe.PostAsync("subscriptions",
        [
            ("customer", CustomerId), ("items[0][price]", price), ("metadata[kind]", "membership"),
            ("metadata[account_id]", AccountId.ToString()), .. extra,
        ]);
        SubscriptionId = subscription.GetProperty("id").GetString()!;
    }

    /// <summary>Changes the card the customer pays with from now on.</summary>
    public async Task SetCardAsync(string paymentMethod)
    {
        var attached = await Stripe.PostAsync($"payment_methods/{paymentMethod}/attach", ("customer", CustomerId));
        await Stripe.PostAsync("customers/" + CustomerId, ("invoice_settings[default_payment_method]", attached.GetProperty("id").GetString()!));
    }

    /// <summary>Moves Stripe's test clock (and ours) and waits until Stripe has finished billing.</summary>
    public async Task AdvanceToAsync(DateTimeOffset instant)
    {
        await Stripe.PostAsync($"test_helpers/test_clocks/{ClockId}/advance", ("frozen_time", instant.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)));
        for (var i = 0; i < 90; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(2));
            var status = (await Stripe.GetAsync("test_helpers/test_clocks/" + ClockId)).GetProperty("status").GetString();
            if (status == "ready")
            {
                Clock.SetUtcNow(instant);
                return;
            }

            Assert.NotEqual("internal_failure", status);
        }

        Assert.Fail("The Stripe test clock did not finish advancing.");
    }

    /// <summary>Reads the new events of this customer until none of <paramref name="expected"/> is missing (Stripe publishes them late).</summary>
    public async Task<List<(string Type, string Json)>> NewEventsAsync(params string[] expected)
    {
        var found = new List<(string Type, string Json)>();
        for (var attempt = 0; attempt < 20; attempt++)
        {
            found = await ReadEventsAsync();
            if (expected.All(type => found.Any(e => e.Type == type)))
            {
                break;
            }

            await Task.Delay(TimeSpan.FromSeconds(2));
        }

        var missing = expected.Where(type => found.All(e => e.Type != type)).ToArray();
        Assert.True(missing.Length == 0, "Stripe did not publish: " + string.Join(", ", missing));
        return found;
    }

    private async Task<List<(string Type, string Json)>> ReadEventsAsync()
    {
        var query = "events?limit=100&" + string.Join('&', EventTypes.Select(t => "types[]=" + t));
        var found = new List<(string Type, string Json)>();
        string? after = null;
        for (var page = 0; page < 5; page++)
        {
            var list = await Stripe.GetAsync(query + (after is null ? string.Empty : "&starting_after=" + after));
            foreach (var evt in list.GetProperty("data").EnumerateArray())
            {
                var id = after = evt.GetProperty("id").GetString()!;
                var target = evt.GetProperty("data").GetProperty("object");
                if (!_delivered.Contains(id) && target.TryGetProperty("customer", out var c) && c.ValueKind == JsonValueKind.String && c.GetString() == CustomerId)
                {
                    found.Add((evt.GetProperty("type").GetString()!, evt.GetRawText()));
                }
            }

            if (!list.GetProperty("has_more").GetBoolean())
            {
                break;
            }
        }

        found.Reverse(); // Stripe lists newest first
        return found;
    }

    /// <summary>Waits for the <paramref name="expected"/> event types and delivers everything new in order.</summary>
    public async Task DeliverAsync(params string[] expected)
    {
        foreach (var (_, json) in await NewEventsAsync(expected))
        {
            await PostAsync(json);
        }
    }

    /// <summary>Signs a real event body with the local secret and posts it; returns the processing status.</summary>
    public async Task<string> PostAsync(string json)
    {
        using (var evt = JsonDocument.Parse(json))
        {
            if (_delivered.Add(evt.RootElement.GetProperty("id").GetString()!))
            {
                Posted.Add(json);
            }
        }

        var timestamp = Clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var signature = Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(WebhookSecret), Encoding.UTF8.GetBytes(timestamp + "." + json)));
        using var client = _factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
        using var request = new HttpRequestMessage(HttpMethod.Post, "/webhooks/stripe") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        request.Headers.Add("Stripe-Signature", $"t={timestamp},v1={signature}");
        return await BillingHost.StatusOfAsync(await client.SendAsync(request));
    }

    public async Task<T> WithGateway<T>(Func<IStripeGateway, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<IStripeGateway>());
    }

    public async Task<T> WithDb<T>(Func<MembershipDbContext, Task<T>> action)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<MembershipDbContext>());
    }

    public async Task<int> RunExpiryJobAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IMembershipJobs>().ExpirePeriodsAsync();
    }

    public async Task<bool> IsMemberAsync()
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<MembershipStateReader>().ReadAsync(AccountId, default)).IsMember;
    }

    public Task<List<MembershipPeriod>> PeriodsAsync() =>
        WithDb(db => db.Periods.AsNoTracking().Where(p => p.AccountId == AccountId).OrderBy(p => p.StartsAt).ToListAsync());

    public Task<List<Payment>> PaymentsAsync() =>
        WithDb(db => db.Payments.AsNoTracking().Where(p => p.AccountId == AccountId).OrderBy(p => p.PaidAt).ToListAsync());

    public Task<Subscription> SubscriptionAsync() =>
        WithDb(db => db.Subscriptions.AsNoTracking().SingleAsync(s => s.AccountId == AccountId));

    public IReadOnlyList<string> MailTemplates() => [.. Mails.For(AccountId).Select(m => m.Template)];

    public async ValueTask DisposeAsync()
    {
        try
        {
            // Deleting the clock deletes its customer and cancels the subscription: nothing is left in the test account.
            if (ClockId.Length > 0)
            {
                await Stripe.DeleteAsync("test_helpers/test_clocks/" + ClockId);
            }
        }
        finally
        {
            Stripe.Dispose();
            await _factory.DisposeAsync();
        }
    }
}
