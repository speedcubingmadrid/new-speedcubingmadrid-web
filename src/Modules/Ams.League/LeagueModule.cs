using Ams.League.Application;
using Ams.League.Contracts;
using Ams.League.Infrastructure;
using Ams.SharedKernel.Persistence;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.League;

/// <summary>Composition entry points of the League module (phase 2); the only public types besides <c>Contracts</c>.</summary>
public static class LeagueModule
{
    public static IServiceCollection AddLeagueModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleDbContext<LeagueDbContext>(LeagueDbContext.Schema, withOutbox: false);
        services.AddScoped<PersonRanksProvider>();
        services.AddScoped<SeasonSetupService>();
        services.AddScoped<SeasonScoringService>();
        services.AddScoped<ILeagueApi, LeagueApi>();
        return services;
    }

    /// <summary>No endpoints yet: the panel (PR 3) and the public pages (PR 4) add them.</summary>
    public static IEndpointRouteBuilder MapLeagueEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return endpoints;
    }
}
