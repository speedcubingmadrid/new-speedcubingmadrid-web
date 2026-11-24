using Ams.Competitions.Application;
using Ams.Competitions.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Routing;

namespace Ams.Competitions.Endpoints;

internal static class CompetitionsEndpoints
{
    public const string RoutePrefix = "/api/competitions";

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup(RoutePrefix).AllowAnonymous();
        group.MapGet("/upcoming", GetUpcomingAsync).WithName("GetUpcomingCompetitions");
        return endpoints;
    }

    private static async Task<Results<Ok<UpcomingCompetitionsResponse>, ValidationProblem>> GetUpcomingAsync(
        string? scope,
        UpcomingCompetitionsQuery query,
        CancellationToken cancellationToken)
    {
        if (!UpcomingCompetitionsQuery.TryParseScope(scope, out var parsed))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["scope"] = ["Must be 'madrid' or 'spain'."],
            });
        }

        return TypedResults.Ok(await query.GetAsync(parsed, cancellationToken));
    }
}
