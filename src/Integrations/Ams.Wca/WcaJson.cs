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

    /// <summary>The <c>me</c> or <c>user</c> object of the API. Only id, WCA ID, name and country are read (the payload may carry an e-mail: never kept).</summary>
    public static WcaPerson ParsePerson(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("id", out var id) || !id.TryGetInt32(out var userId) || userId <= 0)
        {
            throw new JsonException("WCA user payload has no valid id.");
        }

        var name = (Optional(e, "name") ?? string.Empty).Trim();
        var country = Optional(e, "country_iso2")?.Trim().ToUpperInvariant();
        return new WcaPerson(
            userId,
            NormalizeWcaId(Optional(e, "wca_id")),
            name.Length > 200 ? name[..200] : name,
            country is { Length: 2 } && country.All(char.IsAsciiLetterUpper) ? country : null);
    }

    /// <summary>A WCA ID (<c>2015GARC01</c>) in upper case, or null when absent or malformed.</summary>
    public static string? NormalizeWcaId(string? value)
    {
        var v = value?.Trim().ToUpperInvariant();
        return v is { Length: 10 }
            && v[..4].All(char.IsAsciiDigit)
            && v[4..8].All(char.IsAsciiLetterUpper)
            && v[8..].All(char.IsAsciiDigit)
                ? v
                : null;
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
