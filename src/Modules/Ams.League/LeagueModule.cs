using Ams.League.Admin;
using Ams.League.Application;
using Ams.League.Contracts;
using Ams.League.Infrastructure;
using Ams.League.Public;
using Ams.Membership.Contracts;
using Ams.SharedKernel.Domain;
using Ams.SharedKernel.Persistence;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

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
        services.AddScoped<LeagueJobService>();
        services.AddScoped<OptOutService>();
        services.AddScoped<FamilyRequestService>();
        services.AddScoped<LeagueNightlyService>();
        services.AddScoped<WcaReminderService>();
        services.AddScoped<IDomainEventHandler<AccountErased>, LeagueErasureHandler>();
        services.AddScoped<LeagueAdminQueries>();
        services.AddScoped<LeaguePublicQueries>();
        services.AddScoped<ILeagueApi, LeagueApi>();

        // The host replaces it with Hangfire's heavy queue when Hangfire is on.
        services.TryAddSingleton<ILeagueJobScheduler, InProcessLeagueJobScheduler>();
        return services;
    }

    /// <summary>Panel API (PR 3), public pages and "Mi cuenta" (PR 4).</summary>
    public static IEndpointRouteBuilder MapLeagueEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        LeaguePublicEndpoints.Map(endpoints);
        return LeagueAdminEndpoints.Map(endpoints);
    }
}
