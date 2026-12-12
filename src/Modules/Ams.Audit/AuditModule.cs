using Ams.Audit.Alerts;
using Ams.Audit.Infrastructure;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Persistence;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Audit;

/// <summary>Composition entry points of the Audit module (append-only <c>audit.audit_log</c>, D-007).</summary>
public static class AuditModule
{
    public static IServiceCollection AddAuditModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.AddModuleDbContext<AuditDbContext>(AuditDbContext.Schema, withOutbox: false);
        services.AddScoped<IAuditLog, AuditLog>();
        services.AddScoped<Contracts.IAuditApi, AuditReader>();
        services.AddScoped<ISensitiveAccessLog, SensitiveAccessLog>();
        services.AddScoped<ILegalRecordStore, LegalRecordStore>();
        services.AddScoped<LegalRecordService>();
        services.AddScoped<Contracts.IAuditRetentionJob, AuditRetentionService>();
        services.AddOptions<SecurityAlertOptions>()
            .Bind(configuration.GetSection(SecurityAlertOptions.SectionName))
            .PostConfigure(o =>
            {
                // Same alias as the board's other mails unless a dedicated address is set.
                if (string.IsNullOrWhiteSpace(o.AlertEmail))
                {
                    o.AlertEmail = configuration["Membership:BoardEmail"] ?? configuration["Alerts:BoardEmail"] ?? string.Empty;
                }
            });
        services.AddScoped<Contracts.ISecurityAlertJobs, SecurityAlertService>();
        return services;
    }

    public static IEndpointRouteBuilder MapAuditEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        AuditEndpoints.Map(endpoints);
        return LegalRecordEndpoints.Map(endpoints);
    }
}
