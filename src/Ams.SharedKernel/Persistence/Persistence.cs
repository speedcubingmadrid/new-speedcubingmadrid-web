using Ams.SharedKernel.Domain;
using Ams.SharedKernel.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Ams.SharedKernel.Persistence;

/// <summary>Applies the migrations of one module DbContext.</summary>
public interface IModuleMigrator
{
    string Name { get; }

    Task MigrateAsync(CancellationToken cancellationToken);
}

internal sealed class DbContextMigrator<TContext>(TContext db, string schema) : IModuleMigrator
    where TContext : DbContext
{
    public string Name => schema;

    public Task MigrateAsync(CancellationToken cancellationToken) => db.Database.MigrateAsync(cancellationToken);
}

/// <summary>
/// Applies every module's migrations at startup, serialized across instances with a PostgreSQL advisory lock.
/// Registered before the other hosted services, so a failure aborts startup (fail fast).
/// </summary>
public sealed partial class MigrationRunner(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<MigrationRunner> logger) : IHostedService
{
    /// <summary>Arbitrary constant shared by all instances ("AMS" in ASCII).</summary>
    private const long LockKey = 0x414D53;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var connectionString = configuration.GetConnectionString(ModuleDbExtensions.ConnectionStringName)
            ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");

        await using var lockConnection = new NpgsqlConnection(connectionString);
        await lockConnection.OpenAsync(cancellationToken);
        await using (var acquire = new NpgsqlCommand($"SELECT pg_advisory_lock({LockKey})", lockConnection))
        {
            await acquire.ExecuteNonQueryAsync(cancellationToken);
        }

        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            foreach (var migrator in scope.ServiceProvider.GetServices<IModuleMigrator>())
            {
                LogApplying(migrator.Name);
                await migrator.MigrateAsync(cancellationToken);
            }
        }
        finally
        {
            // Closing the connection would release it too; unlock explicitly for clarity.
            await using var release = new NpgsqlCommand($"SELECT pg_advisory_unlock({LockKey})", lockConnection);
            await release.ExecuteNonQueryAsync(CancellationToken.None);
        }
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying migrations for module {Module}")]
    private partial void LogApplying(string module);
}

public static class ModuleDbExtensions
{
    public const string ConnectionStringName = "Default";

    /// <summary>
    /// Registers the shared building blocks once: <see cref="TimeProvider"/>, the in-memory event publisher,
    /// the <see cref="MigrationRunner"/> and the <see cref="OutboxDispatcher"/> (in this order: hosted services start sequentially).
    /// </summary>
    public static IServiceCollection AddSharedKernel(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<DomainEventsToOutboxInterceptor>();
        services.TryAddScoped<IDomainEventPublisher, InMemoryDomainEventPublisher>();
        services.Configure<OutboxOptions>(configuration.GetSection("Outbox"));
        services.AddOptions<Configuration.AppOptions>()
            .Bind(configuration.GetSection(Configuration.AppOptions.SectionName))
            .Validate(o => Enum.IsDefined(o.Mode), "App:Mode must be Staging or Production.")
            .ValidateOnStart();
        services.AddHostedService<MigrationRunner>();
        services.AddHostedService<OutboxDispatcher>();
        return services;
    }

    /// <summary>
    /// Registers a module DbContext: Npgsql, snake_case naming, migrations history table in the module schema,
    /// domain events to outbox, and (optionally) the module's <see cref="IOutboxStore"/>. Always registers its <see cref="IModuleMigrator"/>.
    /// The context must call <c>HasDefaultSchema(schema)</c> in <c>OnModelCreating</c>.
    /// </summary>
    public static IServiceCollection AddModuleDbContext<TContext>(this IServiceCollection services, string schema, bool withOutbox = true)
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(schema);

        services.TryAddSingleton<DomainEventsToOutboxInterceptor>();
        services.AddDbContext<TContext>((sp, options) =>
        {
            var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString(ConnectionStringName)
                ?? throw new InvalidOperationException("ConnectionStrings:Default is not configured.");
            options
                .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable("__ef_migrations_history", schema))
                .UseSnakeCaseNamingConvention()
                .AddInterceptors(sp.GetRequiredService<DomainEventsToOutboxInterceptor>());
        });
        services.AddScoped<IModuleMigrator>(sp => new DbContextMigrator<TContext>(sp.GetRequiredService<TContext>(), schema));
        if (withOutbox)
        {
            services.AddScoped<IOutboxStore>(sp => new EfOutboxStore<TContext>(sp.GetRequiredService<TContext>(), schema));
        }

        return services;
    }
}

