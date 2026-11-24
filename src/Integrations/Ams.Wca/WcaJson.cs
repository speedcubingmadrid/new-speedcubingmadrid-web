using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ams.Wca;

internal static class WcaJson
{
    // Personal data (emails, avatars, names of delegates/organizers) is not needed and not stored.
    private static readonly string[] DroppedFromRaw = ["delegates", "organizers"];

    public static WcaCompetition ParseCompetition(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("WCA competition payload is not a JSON object.");
        }

        return new WcaCompetition(
            Id: Required(e, "id"),
            Name: Required(e, "name"),
            City: Optional(e, "city") ?? string.Empty,
            CountryIso2: Optional(e, "country_iso2") ?? string.Empty,
            StartDate: RequiredDate(e, "start_date"),
            EndDate: RequiredDate(e, "end_date"),
            AnnouncedAt: OptionalInstant(e, "announced_at"),
            CancelledAt: OptionalInstant(e, "cancelled_at"),
            Url: Optional(e, "url"),
            Venue: Optional(e, "venue"),
            Raw: StripPersonalData(e));
    }

    private static JsonElement StripPersonalData(JsonElement e)
    {
        var node = JsonNode.Parse(e.GetRawText())!.AsObject();
        foreach (var key in DroppedFromRaw)
        {
            node.Remove(key);
        }

        using var doc = JsonDocument.Parse(node.ToJsonString());
        return doc.RootElement.Clone();
    }

    private static string? Optional(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static string Required(JsonElement e, string name) =>
        Optional(e, name) is { Length: > 0 } v ? v : throw new JsonException($"WCA payload misses '{name}'.");

    private static DateOnly RequiredDate(JsonElement e, string name) =>
        DateOnly.TryParseExact(Optional(e, name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : throw new JsonException($"WCA payload has no valid '{name}'.");

    private static DateTimeOffset? OptionalInstant(JsonElement e, string name) =>
        DateTimeOffset.TryParse(Optional(e, name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var d)
            ? d
            : null;
}
