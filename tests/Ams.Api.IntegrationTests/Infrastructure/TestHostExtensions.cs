using Ams.SharedKernel.Outbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Ams.Api.IntegrationTests.Infrastructure;

internal static class TestHostExtensions
{
    /// <summary>
    /// Derived hosts (<c>WithWebHostBuilder</c>) share the fixture database. If they also ran an outbox dispatcher they
    /// would compete with the fixture's dispatcher and publish events to their own handler instances, so only the
    /// fixture host dispatches (this made <c>OutboxTests</c> flaky in full runs).
    /// </summary>
    public static IServiceCollection RemoveOutboxDispatcher(this IServiceCollection services)
    {
        var descriptors = services
            .Where(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(OutboxDispatcher))
            .ToList();
        foreach (var descriptor in descriptors)
        {
            services.Remove(descriptor);
        }

        return services;
    }
}
