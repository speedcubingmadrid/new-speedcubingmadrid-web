using Ams.Content.Contracts;
using Ams.Content.Endpoints;
using Ams.Content.Galleries;
using Ams.Content.Infrastructure;
using Ams.Google;
using Ams.SharedKernel.Persistence;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Content;

/// <summary>Composition entry points of the Content module; the only public types besides <c>Contracts</c>.</summary>
public static class ContentModule
{
    public static IServiceCollection AddContentModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleDbContext<ContentDbContext>(ContentDbContext.Schema);
        services.AddGoogleIntegration(configuration);
        services.Configure<GalleryOptions>(configuration.GetSection(GalleryOptions.SectionName));
        services.AddSingleton<GalleryStore>();
        services.AddScoped<GalleryService>();
        services.AddScoped<GallerySyncService>();
        services.AddScoped<IContentJobs>(sp => sp.GetRequiredService<GallerySyncService>());
        return services;
    }

    public static IEndpointRouteBuilder MapContentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        GalleryEndpoints.Map(endpoints);
        return ContentEndpoints.Map(endpoints);
    }
}
