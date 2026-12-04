using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ams.Api.IntegrationTests.Infrastructure;

namespace Ams.Api.IntegrationTests;

/// <summary>
/// The panel's API types are generated from <c>panel/openapi/v1.json</c> (D-059). This test compares the document the API serves
/// with that committed snapshot, so an endpoint change cannot reach the panel without the snapshot (and the generated types)
/// being refreshed. Refresh with <c>UPDATE_OPENAPI_SNAPSHOT=1 dotnet test --filter OpenApiSnapshotTests</c>, then
/// <c>npm run gen:api</c> in <c>panel/</c>.
/// </summary>
[Collection(ApiTestGroup.Name)]
public class OpenApiSnapshotTests(ApiFixture fixture)
{
    private const string UpdateVariable = "UPDATE_OPENAPI_SNAPSHOT";

    [Fact]
    public async Task Served_document_matches_the_committed_panel_snapshot()
    {
        using var client = fixture.Factory.CreateClient();
        var response = await client.GetAsync("/openapi/v1.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var actual = Normalize(await response.Content.ReadAsStringAsync());
        var path = SnapshotPath();

        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, actual);
            return;
        }

        Assert.True(File.Exists(path), $"Missing OpenAPI snapshot {path}. Create it with {UpdateVariable}=1.");
        var expected = Normalize(await File.ReadAllTextAsync(path));
        Assert.True(
            expected == actual,
            $"The OpenAPI document served by the API differs from panel/openapi/v1.json. If the API change is intended, run "
            + $"`{UpdateVariable}=1 dotnet test --filter OpenApiSnapshotTests`, then `npm run gen:api` in panel/, and commit both.");
    }

    /// <summary>Stable text: <c>servers</c> removed (the host name depends on the environment), object keys sorted, two-space indent, LF, trailing newline.</summary>
    internal static string Normalize(string json)
    {
        var root = JsonNode.Parse(json)!.AsObject();
        root.Remove("servers");
        var sorted = Sort(root)!;
        return sorted.ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
            .ReplaceLineEndings("\n") + "\n";
    }

    private static JsonNode? Sort(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => KeyValuePair.Create(p.Key, Sort(p.Value)))),
        JsonArray arr => new JsonArray(arr.Select(Sort).ToArray()),
        _ => node?.DeepClone(),
    };

    private static string SnapshotPath([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "..", "..", "panel", "openapi", "v1.json"));
}
