using System.Text.Json;

namespace Ams.Wca;

/// <summary>A WCA competition (subset of fields). <see cref="Raw"/> keeps the payload for storage.</summary>
public sealed record WcaCompetition(
    string Id,
    string Name,
    string City,
    string CountryIso2,
    DateOnly StartDate,
    DateOnly EndDate,
    DateTimeOffset? AnnouncedAt,
    DateTimeOffset? CancelledAt,
    string? Url,
    string? Venue,
    JsonElement Raw)
{
    public bool IsCancelled => CancelledAt is not null;
}
