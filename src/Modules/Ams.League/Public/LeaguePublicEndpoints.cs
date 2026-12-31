using Ams.League.Infrastructure;
using Ams.SharedKernel.Auditing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace Ams.League.Public;

/// <summary>
/// Public league pages (anonymous, <c>Cache-Control: public, max-age=300</c>; the web shows what is stored with the date of
/// the last update) and "Mi cuenta → Liga" (signed in, the account being acted on, never cached).
/// </summary>
internal static class LeaguePublicEndpoints
{
    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var league = endpoints.MapGroup("/api/league").AllowAnonymous().AddEndpointFilter(PublicCache);
        league.MapGet("/seasons", (LeaguePublicQueries q, CancellationToken ct) => q.SeasonsAsync(ct)).Produces<IReadOnlyList<PublicSeason>>();
        league.MapGet("/standings", Standings).Produces<PublicStandings>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        league.MapGet("/seasons/{code}/competitions/{competitionId}", Competition)
            .Produces<PublicCompetitionResults>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);

        endpoints.MapGet("/api/me/league", Mine).RequireAuthorization().AddEndpointFilter(NoStore).Produces<MyLeague>().ProducesProblem(StatusCodes.Status401Unauthorized);
        return endpoints;
    }

    private static ValueTask<object?> PublicCache(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "public, max-age=300";
        return next(context);
    }

    private static ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "private, no-store";
        return next(context);
    }

    private static string? Track(string? track) => track switch
    {
        null or "" or TrackCode.Standard => TrackCode.Standard,
        TrackCode.Family => TrackCode.Family,
        _ => null,
    };

    private static ProblemHttpResult NotFound() => TypedResults.Problem(
        title: "No existe esa temporada o competición.", statusCode: 404, extensions: new Dictionary<string, object?> { ["code"] = "not_found" });

    private static ProblemHttpResult BadTrack() => TypedResults.Problem(
        title: "La clasificación es «standard» o «family».", statusCode: 400, extensions: new Dictionary<string, object?> { ["code"] = "track_invalid" });

    /// <summary>Standings of a season (<c>season</c> = code; none = the current one) and track.</summary>
    private static async Task<IResult> Standings(string? season, string? track, LeaguePublicQueries q, CancellationToken ct)
    {
        if (Track(track) is not { } t)
        {
            return BadTrack();
        }

        return await q.StandingsAsync(season, t, ct) is { } standings ? TypedResults.Ok(standings) : NotFound();
    }

    private static async Task<IResult> Competition(string code, string competitionId, string? track, LeaguePublicQueries q, CancellationToken ct)
    {
        if (Track(track) is not { } t)
        {
            return BadTrack();
        }

        return await q.CompetitionAsync(code, competitionId, t, ct) is { } results ? TypedResults.Ok(results) : NotFound();
    }

    private static async Task<IResult> Mine(ICurrentUser user, LeaguePublicQueries q, CancellationToken ct)
    {
        if (user.AccountId is not { } real)
        {
            return TypedResults.Unauthorized();
        }

        return TypedResults.Ok(await q.MineAsync(user.ActingAsId ?? real, ct));
    }
}
