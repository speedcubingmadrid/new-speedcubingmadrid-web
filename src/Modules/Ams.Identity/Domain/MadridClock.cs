namespace Ams.Identity.Domain;

/// <summary>Resolves "today" as a calendar date in the Europe/Madrid time zone.</summary>
internal static class MadridClock
{
    private static readonly TimeZoneInfo Madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");

    public static TimeZoneInfo Zone => Madrid;

    public static DateOnly Today(TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(timeProvider);
        var local = TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), Madrid);
        return DateOnly.FromDateTime(local.DateTime);
    }
}
