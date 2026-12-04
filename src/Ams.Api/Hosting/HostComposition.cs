using Ams.Identity;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Logging;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Serilog;
using Serilog.Formatting.Compact;

namespace Ams.Api.Hosting;

internal static class HostComposition
{
    /// <summary>Serilog: JSON to stdout, correlation id enrichment, <c>[Sensitive]</c> masking.</summary>
    public static WebApplicationBuilder AddApiLogging(this WebApplicationBuilder builder)
    {
        builder.Host.UseSerilog((context, services, logger) => logger
            .ReadFrom.Configuration(context.Configuration)
            .ReadFrom.Services(services)
            .Enrich.FromLogContext()
            .Destructure.With<SensitiveDestructuringPolicy>()
            .WriteTo.Console(new RenderedCompactJsonFormatter()));
        return builder;
    }

    public static IServiceCollection AddApiHost(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddProblemDetails(options => options.CustomizeProblemDetails = context =>
            context.ProblemDetails.Extensions["correlationId"] = context.HttpContext.TraceIdentifier);
        services.AddExceptionHandler<GlobalExceptionHandler>();

        services.AddOptions<ForwardedHeadersOptions>().Configure<IConfiguration>((options, config) =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            // Trust only the reverse proxy: loopback (default) plus the Docker network(s) Caddy lives in.
            foreach (var network in (config["ForwardedHeaders:TrustedNetworks"] ?? string.Empty)
                         .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
            }
        });

        var dataProtection = services.AddDataProtection().SetApplicationName("Ams");
        var keysPath = configuration["DataProtection:KeysPath"];
        if (!string.IsNullOrWhiteSpace(keysPath))
        {
            dataProtection.PersistKeysToFileSystem(new DirectoryInfo(keysPath));
        }

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUser, HttpCurrentUser>();

        services.AddOpenApi(options => options.AddSchemaTransformer((schema, _, _) =>
        {
            // The Web serializer defaults let numbers be read from strings, so the generator documents them as "number | string".
            // The API only ever writes real numbers: document exactly that (the generated panel types would be `number | string`).
            if (schema.Type is { } type && (type.HasFlag(JsonSchemaType.Integer) || type.HasFlag(JsonSchemaType.Number)) && type.HasFlag(JsonSchemaType.String))
            {
                schema.Type = type & ~JsonSchemaType.String;
                schema.Pattern = null;
            }

            return Task.CompletedTask;
        }));
        services.AddHealthChecks().AddCheck<PostgresHealthCheck>("postgres", tags: ["ready"]);

        services.Configure<AlertsOptions>(configuration.GetSection(AlertsOptions.SectionName));
        services.AddSingleton(sp => new ErrorBurstDetector(sp.GetRequiredService<IOptions<AlertsOptions>>().Value.ServerErrors, sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<BoardAlertMailer>();
        services.AddSingleton<ServerErrorAlerter>();
        services.AddHostedService<MemoryWatchdog>();
        services.Configure<AnalyticsOptions>(configuration.GetSection(AnalyticsOptions.SectionName));
        services.AddScoped<AnalyticsReportJob>();
        return services;
    }

    public static WebApplication UseApiPipeline(this WebApplication app)
    {
        app.UseForwardedHeaders();
        app.UseMiddleware<SecurityHeadersMiddleware>();
        app.UseMiddleware<CorrelationIdMiddleware>();
        app.UseSerilogRequestLogging();
        app.UseMiddleware<ServerErrorAlertMiddleware>();
        app.UseExceptionHandler();
        app.UseStatusCodePages();
        app.UseIdentity();
        app.UseHangfireJobs();
        return app;
    }

    public static WebApplication MapApiEndpoints(this WebApplication app)
    {
        app.MapHealthChecks("/health", new() { Predicate = _ => false });
        app.MapHealthChecks("/health/ready", new() { Predicate = check => check.Tags.Contains("ready") });
        app.MapSystemEndpoints();
        app.MapAdminSystemEndpoints();

        if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("OpenApi:Enabled"))
        {
            app.MapOpenApi();
        }

        return app;
    }
}
