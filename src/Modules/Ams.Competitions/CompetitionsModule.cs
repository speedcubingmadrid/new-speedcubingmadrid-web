using Ams.Competitions.Application;
using Ams.Competitions.Contracts;
using Ams.Competitions.Endpoints;
using Ams.Competitions.Infrastructure;
using Ams.SharedKernel.Persistence;
using Ams.Wca;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Competitions;

/// <summary>Composition entry points of the Competitions module; the only public types besides <c>Contracts</c>.</summary>
public static class CompetitionsModule
{
    public static IServiceCollection AddCompetitionsModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleDbContext<CompetitionsDbContext>(CompetitionsDbContext.Schema);
        services.AddWcaClient(configuration);
        services.AddSingleton<UpcomingCompetitionsCache>();
        services.AddScoped<CompetitionSyncService>();
        services.AddScoped<CompetitionResultsService>();
        services.AddScoped<ICompetitionsApi, CompetitionsApi>();
        services.AddScoped<UpcomingCompetitionsQuery>();
        return services;
    }

    public static IEndpointRouteBuilder MapCompetitionsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return CompetitionsEndpoints.Map(endpoints);
    }
}
