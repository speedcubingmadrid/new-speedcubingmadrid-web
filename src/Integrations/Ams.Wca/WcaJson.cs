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

    /// <summary>Results array: only event, round type, position and WCA ID are kept (names and times are not needed).</summary>
    public static IReadOnlyList<WcaResult> ParseResults(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("WCA results response is not a JSON array.");
        }

        var list = new List<WcaResult>();
        foreach (var r in e.EnumerateArray())
        {
            var wcaId = NormalizeWcaId(Optional(r, "wca_id"));
            if (wcaId is null || !r.TryGetProperty("pos", out var pos) || !pos.TryGetInt32(out var position) || position <= 0)
            {
                continue;
            }

            list.Add(new WcaResult(Required(r, "event_id"), Required(r, "round_type_id"), position, wcaId));
        }

        return list;
    }

    /// <summary>Public name and <c>personal_records</c> of a person: world rank of the single and the average per event.</summary>
    public static WcaPersonRanks ParsePersonRanks(JsonElement e)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("person", out var person) || person.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("WCA person response has no 'person' object.");
        }

        var name = (Optional(person, "name") ?? string.Empty).Trim();
        var result = new Dictionary<string, WcaEventRanks>(StringComparer.Ordinal);
        var personal = new Dictionary<string, WcaEventRecord>(StringComparer.Ordinal);
        int? count = e.TryGetProperty("competition_count", out var c) && c.TryGetInt32(out var n) && n >= 0 ? n : null;
        var ranks = new WcaPersonRanks(name.Length > 200 ? name[..200] : name, result, personal, count);
        if (!e.TryGetProperty("personal_records", out var records) || records.ValueKind != JsonValueKind.Object)
        {
            return ranks;
        }

        foreach (var ev in records.EnumerateObject())
        {
            var average = WorldRank(ev.Value, "average");
            var single = WorldRank(ev.Value, "single");
            if (average is not null || single is not null)
            {
                result[ev.Name] = new WcaEventRanks(average, single);
                personal[ev.Name] = new WcaEventRecord(
                    Number(ev.Value, "single", "best"),
                    single,
                    Number(ev.Value, "single", "national_rank"),
                    Number(ev.Value, "average", "best"),
                    average,
                    Number(ev.Value, "average", "national_rank"));
            }
        }

        return ranks;
    }

    private static int? Number(JsonElement record, string kind, string field) =>
        record.ValueKind == JsonValueKind.Object
        && record.TryGetProperty(kind, out var k) && k.ValueKind == JsonValueKind.Object
        && k.TryGetProperty(field, out var v) && v.TryGetInt32(out var value) && value > 0
            ? value
            : null;

    private static int? WorldRank(JsonElement record, string kind) =>
        record.ValueKind == JsonValueKind.Object
        && record.TryGetProperty(kind, out var k) && k.ValueKind == JsonValueKind.Object
        && k.TryGetProperty("world_rank", out var rank) && rank.TryGetInt32(out var value) && value > 0
            ? value
            : null;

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
