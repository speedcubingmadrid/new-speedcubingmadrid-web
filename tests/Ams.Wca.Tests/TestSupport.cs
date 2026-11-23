using System.Net;
using System.Text;
using Ams.Wca;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Wca.Tests;

internal sealed class StubHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
{
    private int _calls;

    public List<(Uri Uri, DateTimeOffset At, string? UserAgent)> Requests { get; } = [];

    public int Calls => _calls;

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var n = Interlocked.Increment(ref _calls);
        lock (Requests)
        {
            Requests.Add((request.RequestUri!, DateTimeOffset.UtcNow, request.Headers.UserAgent.ToString()));
        }

        return Task.FromResult(respond(request, n));
    }
}

internal static class TestSupport
{
    public static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name), Encoding.UTF8);

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    public static string Comp(string id, string city = "Madrid", string start = "2027-01-01", string? cancelledAt = null) =>
        $$"""
        {"id":"{{id}}","name":"{{id}} name","city":"{{city}}","country_iso2":"ES","start_date":"{{start}}","end_date":"{{start}}",
         "announced_at":"2026-10-01T10:00:00.000Z","cancelled_at":{{(cancelledAt is null ? "null" : $"\"{cancelledAt}\"")}},
         "url":"https://example.org/{{id}}","venue":"V","delegates":[{"email":"x@example.org"}],"organizers":[]}
        """;

    /// <summary>Builds the real client over a stub primary handler, with tiny delays so tests are fast.</summary>
    public static (IWcaClient Client, ServiceProvider Provider) Build(
        StubHandler handler, Dictionary<string, string?>? config = null)
    {
        var values = new Dictionary<string, string?>
        {
            ["Wca:MinRequestInterval"] = "00:00:00.005",
            ["Wca:RetryDelays:0"] = "00:00:00.010",
            ["Wca:RetryDelays:1"] = "00:00:00.020",
        };
        foreach (var kv in config ?? [])
        {
            values[kv.Key] = kv.Value;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddWcaClient(configuration);
        services.AddHttpClient(WcaServiceCollectionExtensions.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => handler);
        var provider = services.BuildServiceProvider();
        return (provider.GetRequiredService<IWcaClient>(), provider);
    }
}
