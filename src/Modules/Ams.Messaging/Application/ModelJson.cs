using System.Text.Json;

namespace Ams.Messaging.Application;

/// <summary>Model (de)serialisation: the queue stores the model as JSON and the renderer reads it back as plain .NET values.</summary>
internal static class ModelJson
{
    public static string Serialize(IReadOnlyDictionary<string, object?> model) => JsonSerializer.Serialize(model);

    public static Dictionary<string, object?> Deserialize(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object
            ? ReadObject(doc.RootElement)
            : throw new JsonException("The e-mail model must be a JSON object.");
    }

    private static Dictionary<string, object?> ReadObject(JsonElement element)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            result[property.Name] = ReadValue(property.Value);
        }

        return result;
    }

    private static object? ReadValue(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => ReadObject(element),
        JsonValueKind.Array => element.EnumerateArray().Select(ReadValue).ToList(),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var l) ? (object)l : element.GetDecimal(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };
}
