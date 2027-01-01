using Ams.League.Application;
using Ams.League.Infrastructure;
using Ams.SharedKernel.Results;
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
        var me = endpoints.MapGroup("/api/me/league/family-request").RequireAuthorization().AddEndpointFilter(NoStore);
        me.MapPost("/", RequestFamily).Produces(204).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status409Conflict);
        me.MapDelete("/", CancelFamily).Produces(204).ProducesProblem(StatusCodes.Status404NotFound);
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

    private static async Task<IResult> Mine(ICurrentUser user, LeaguePublicQueries q, FamilyRequestService family, CancellationToken ct)
    {
        if (user.AccountId is not { } real)
        {
            return TypedResults.Unauthorized();
        }

        var subject = user.ActingAsId ?? real;
        var mine = await q.MineAsync(subject, ct);
        return TypedResults.Ok(mine with { Family = await family.StateAsync(subject, ct) });
    }

    private static readonly Dictionary<string, string> FamilyTitles = new(StringComparer.Ordinal)
    {
        ["family_kind_invalid"] = "La solicitud debe ser para entrar o para salir.",
        ["family_comment_too_long"] = "El comentario puede tener como mucho 500 caracteres.",
        ["family_request_pending"] = "Ya tienes una solicitud pendiente.",
        ["family_request_invalid"] = "Tu situación en la División Familiares ha cambiado. Recarga la página.",
        ["no_wca_id"] = "Para participar en la Liga necesitas vincular tu WCA ID.",
        ["not_a_member"] = "La Liga es solo para socios con la cuota al día.",
        ["opted_out"] = "Has pedido no participar en la Liga. Escríbenos si quieres volver.",
        ["family_request_not_found"] = "No tienes ninguna solicitud pendiente.",
    };

    private static ProblemHttpResult FamilyProblem(Error error) => TypedResults.Problem(
        title: FamilyTitles.GetValueOrDefault(error.Code, error.Message),
        statusCode: error.Type switch { ErrorType.NotFound => 404, ErrorType.Conflict => 409, _ => 400 },
        extensions: new Dictionary<string, object?> { ["code"] = error.Code });

    /// <summary>The member (or a guardian acting as them) asks to join or leave Familiares.</summary>
    private static async Task<IResult> RequestFamily(FamilyRequestBody body, ICurrentUser user, FamilyRequestService family, IAuditLog audit, CancellationToken ct)
    {
        if (user.AccountId is not { } real)
        {
            return TypedResults.Unauthorized();
        }

        var subject = user.ActingAsId ?? real;
        var result = await family.CreateAsync(subject, body.Kind ?? string.Empty, body.Comment, real, ct);
        if (result.IsFailure)
        {
            return FamilyProblem(result.Error);
        }

        await audit.RecordAsync("league.family_request_created", "account", subject.ToString(), new { requestId = result.Value, body.Kind }, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> CancelFamily(ICurrentUser user, FamilyRequestService family, IAuditLog audit, CancellationToken ct)
    {
        if (user.AccountId is not { } real)
        {
            return TypedResults.Unauthorized();
        }

        var subject = user.ActingAsId ?? real;
        var result = await family.CancelAsync(subject, real, ct);
        if (result.IsFailure)
        {
            return FamilyProblem(result.Error);
        }

        await audit.RecordAsync("league.family_request_cancelled", "account", subject.ToString(), new { requestId = result.Value }, ct);
        return TypedResults.NoContent();
    }
}
