using Ams.Google;
using Ams.Messaging.Application;
using Ams.Messaging.Contracts;
using Ams.Messaging.Endpoints;
using Ams.Messaging.Infrastructure;
using Ams.SharedKernel.Persistence;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Messaging;

/// <summary>Composition entry points of the Messaging module; the only public types besides <c>Contracts</c>.</summary>
public static class MessagingModule
{
    public static IServiceCollection AddMessagingModule(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleDbContext<MessagingDbContext>(MessagingDbContext.Schema);
        services.AddSingleton(configuration.GetSection(MailOptions.SectionName).Get<MailOptions>() ?? new MailOptions());
        services.AddSingleton<IEmailTransport>(EmailTransportFactory.Create);
        services.AddSingleton<TemplateStore>();
        services.AddSingleton<EmailRenderer>();
        services.AddScoped<SendEmailJob>();
        services.AddScoped<IMessagingJobs, EmailSweeper>();
        services.AddGoogleIntegration(configuration);
        services.AddScoped<IEmailBounceJob, BounceReader>();
        services.AddScoped<IEmailService, EmailService>();
        services.Configure<Domain.EmailRetentionOptions>(configuration.GetSection(Domain.EmailRetentionOptions.SectionName));
        services.AddScoped<MessagingApi>();
        services.AddScoped<IMessagingApi>(sp => sp.GetRequiredService<MessagingApi>());
        services.AddScoped<IEmailRetentionJob>(sp => sp.GetRequiredService<MessagingApi>());
        if (configuration.GetValue("Hangfire:Enabled", true))
        {
            services.AddScoped<IEmailDispatcher, HangfireEmailDispatcher>();
        }
        else
        {
            services.AddScoped<IEmailDispatcher, InlineEmailDispatcher>();
        }

        services.AddContact();
        return services;
    }

    public static IEndpointRouteBuilder MapMessagingEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        return MessagingEndpoints.Map(endpoints);
    }
}

