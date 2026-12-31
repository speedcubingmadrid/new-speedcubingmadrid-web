namespace Ams.League.Application;

/// <summary>WCA event ids the league knows, and the default lists of a new season (technical spec, league algorithm 1).</summary>
internal static class LeagueEvents
{
    /// <summary>The 17 events of the Liga AMS 2026.</summary>
    public static readonly IReadOnlyList<string> DefaultStandard =
    [
        "333", "222", "444", "555", "666", "777", "333fm", "333oh", "333bf", "333mbf", "444bf", "555bf", "clock", "sq1", "minx",
        "pyram", "skewb",
    ];

    /// <summary>Familiares: 3x3, 2x2 and Pyraminx (the "four" of the reglamento is a typo).</summary>
    public static readonly IReadOnlyList<string> DefaultFamily = ["333", "222", "pyram"];

    /// <summary>Every WCA event a season may list (the current ones plus Face Turning Octahedron, announced for 2027).</summary>
    public static readonly IReadOnlySet<string> Known = new HashSet<string>(StringComparer.Ordinal)
    {
        "333", "222", "444", "555", "666", "777", "333bf", "333fm", "333oh", "clock", "minx", "pyram", "skewb", "sq1", "444bf",
        "555bf", "333mbf", "fto",
    };

    /// <summary>Display order of an event (the WCA order of <see cref="DefaultStandard"/>, unknown ones last).</summary>
    public static int Order(string eventId)
    {
        var index = ((List<string>)[.. DefaultStandard]).IndexOf(eventId);
        return index < 0 ? int.MaxValue : index;
    }
}
