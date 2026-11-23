using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Ams.Api.IntegrationTests.Infrastructure;

namespace Ams.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public class HostEndpointsTests(ApiFixture fixture)
{
    private readonly HttpClient _client = fixture.Factory.CreateClient();

    [Fact]
    public async Task Liveness_is_healthy_without_touching_the_database()
    {
        var response = await _client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Readiness_checks_the_database()
    {
        var response = await _client.GetAsync("/health/ready");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task System_info_reports_mode_and_no_secrets()
    {
        var json = await _client.GetFromJsonAsync<JsonElement>("/api/system/info");

        Assert.Equal("Staging", json.GetProperty("mode").GetString());
        Assert.False(string.IsNullOrWhiteSpace(json.GetProperty("version").GetString()));
        Assert.True(json.TryGetProperty("commitSha", out _));
        Assert.Equal(3, json.EnumerateObject().Count());
    }

    [Fact]
    public async Task Openapi_document_is_served_in_development()
    {
        var response = await _client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_route_returns_problem_details_with_the_correlation_id()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/does-not-exist");
        request.Headers.Add("X-Correlation-Id", "test-correlation-123");

        var response = await _client.SendAsync(request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("test-correlation-123", body.GetProperty("correlationId").GetString());
        Assert.Equal("test-correlation-123", response.Headers.GetValues("X-Correlation-Id").Single());
    }

    [Fact]
    public async Task Invalid_inbound_correlation_id_is_replaced()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add("X-Correlation-Id", "bad id with spaces!");

        var response = await _client.SendAsync(request);

        var echoed = response.Headers.GetValues("X-Correlation-Id").Single();
        Assert.NotEqual("bad id with spaces!", echoed);
        Assert.Matches("^[A-Za-z0-9_-]{1,64}$", echoed);
    }
}
