using System.Text.Json;
using Ams.Competitions.Contracts;
using Ams.SharedKernel.Domain;
using Ams.Wca;

namespace Ams.Competitions.Domain;

/// <summary>A WCA competition mirrored locally. The WCA id is the key; rows are never deleted, cancelled ones are only hidden.</summary>
internal sealed class Competition : AggregateRoot<string>
{
    private Competition()
        : base(string.Empty)
    {
    }

    public string Name { get; private set; } = string.Empty;

    public string City { get; private set; } = string.Empty;

    public string CountryIso2 { get; private set; } = string.Empty;

    public DateOnly StartDate { get; private set; }

    public DateOnly EndDate { get; private set; }

    public DateTimeOffset? AnnouncedAt { get; private set; }

    public DateTimeOffset? CancelledAt { get; private set; }

    public bool IsMadrid { get; private set; }

    public string? Url { get; private set; }

    /// <summary>WCA payload (jsonb) without delegates/organizers: never contains personal emails.</summary>
    public string Raw { get; private set; } = "{}";

    public DateTimeOffset FirstSeenAt { get; private set; }

    public DateTimeOffset LastSyncedAt { get; private set; }

    public bool IsCancelled => CancelledAt is not null;

    public string PublicUrl => string.IsNullOrWhiteSpace(Url) ? DefaultUrl(Id) : Url;

    public static string DefaultUrl(string id) => $"https://www.worldcubeassociation.org/competitions/{Uri.EscapeDataString(id)}";

    /// <summary>Creates a row for a competition seen for the first time; raises <see cref="CompetitionAnnounced"/> unless it is already cancelled.</summary>
    public static Competition CreateFrom(WcaCompetition source, bool isMadrid, DateTimeOffset now)
    {
        var competition = new Competition { Id = source.Id, FirstSeenAt = now };
        competition.Apply(source, isMadrid, now);
        if (!competition.IsCancelled)
        {
            competition.Raise(new CompetitionAnnounced(
                now,
                competition.Id,
                competition.Name,
                competition.City,
                competition.StartDate,
                competition.EndDate,
                competition.IsMadrid,
                competition.PublicUrl));
        }

        return competition;
    }

    /// <summary>Overwrites the mutable fields from the latest WCA data.</summary>
    public void Apply(WcaCompetition source, bool isMadrid, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(source);
        Name = source.Name;
        City = source.City;
        CountryIso2 = source.CountryIso2;
        StartDate = source.StartDate;
        EndDate = source.EndDate;
        AnnouncedAt = source.AnnouncedAt;
        CancelledAt = source.CancelledAt;
        IsMadrid = isMadrid;
        Url = source.Url;
        Raw = source.Raw.ValueKind == JsonValueKind.Undefined ? "{}" : source.Raw.GetRawText();
        LastSyncedAt = now;
    }
}
