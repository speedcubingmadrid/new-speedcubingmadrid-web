namespace Ams.Membership.Domain;

/// <summary>The consent types of the spec (<c>membership.consents.type</c>). The order is the display order.</summary>
internal static class ConsentTypes
{
    public const string DataProcessing = "data_processing";
    public const string Telegram = "telegram";
    public const string Photos = "photos";
    public const string PublishData = "publish_data";
    public const string Newsletter = "newsletter";

    public static readonly IReadOnlyList<string> All = [DataProcessing, Telegram, Photos, PublishData, Newsletter];

    /// <summary>Version of the texts shipped as embedded resources. Bump it (new <c>*.v2.md</c> files) when a text changes.</summary>
    public const string CurrentVersion = "v1";

    public static bool IsKnown(string? type) => type is not null && All.Contains(type, StringComparer.Ordinal);

    /// <summary>Only the processing of member data is mandatory (needed to join/pay); the rest are optional.</summary>
    public static bool IsRequired(string type) => type == DataProcessing;
}
