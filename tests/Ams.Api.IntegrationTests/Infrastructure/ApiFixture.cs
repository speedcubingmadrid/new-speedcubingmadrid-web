using Ams.SharedKernel.Domain;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.PostgreSql;

namespace Ams.Api.IntegrationTests.Infrastructure;

public sealed record ProbeEvent(DateTimeOffset OccurredAt, string Name) : DomainEvent(OccurredAt);

public sealed record FailingProbeEvent(DateTimeOffset OccurredAt) : DomainEvent(OccurredAt);

/// <summary>Test double registered in the host: records handled events, throws for <see cref="FailingProbeEvent"/>.</summary>
public sealed class ProbeHandler : IDomainEventHandler<ProbeEvent>, IDomainEventHandler<FailingProbeEvent>
{
    public List<string> Handled { get; } = [];

    public TaskCompletionSource<bool> FirstHandled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task HandleAsync(ProbeEvent domainEvent, CancellationToken cancellationToken = default)
    {
        lock (Handled)
        {
            Handled.Add(domainEvent.Name);
        }

        FirstHandled.TrySetResult(true);
        return Task.CompletedTask;
    }

    public Task HandleAsync(FailingProbeEvent domainEvent, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("probe failure");
}

public sealed class ApiFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureServices(services =>
        {
            services.AddSingleton<ProbeHandler>();
            services.AddSingleton<IDomainEventHandler<ProbeEvent>>(sp => sp.GetRequiredService<ProbeHandler>());
            services.AddSingleton<IDomainEventHandler<FailingProbeEvent>>(sp => sp.GetRequiredService<ProbeHandler>());
        });
    }
}

/// <summary>
/// One PostgreSQL container and one API host shared by all integration tests (the host applies every module migration on start).
/// Configuration goes through environment variables because <c>Program</c> reads some settings while building the host,
/// before <c>WebApplicationFactory</c> overrides apply.
/// </summary>
public sealed class ApiFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17").Build();
    private readonly string _mailDirectory = Path.Combine(Path.GetTempPath(), "ams-it-mail-" + Guid.NewGuid().ToString("N"));

    public ApiFactory Factory { get; private set; } = null!;

    public string ConnectionString => _postgres.GetConnectionString();

    public string MailDirectory => _mailDirectory;

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();
        Environment.SetEnvironmentVariable("ConnectionStrings__Default", _postgres.GetConnectionString());
        Environment.SetEnvironmentVariable("Hangfire__Enabled", "false");
        Environment.SetEnvironmentVariable("AdminAuth__DevLogin", "true");
        Environment.SetEnvironmentVariable("Identity__Hibp__Enabled", "false");
        Environment.SetEnvironmentVariable("App__Mode", "Staging");
        Environment.SetEnvironmentVariable("Mail__Transport", "File");
        Environment.SetEnvironmentVariable("Mail__FileDirectory", _mailDirectory);
        Environment.SetEnvironmentVariable("Outbox__PollInterval", "00:00:00.200");
        Environment.SetEnvironmentVariable("Outbox__MaxAttempts", "3");
        Factory = new ApiFactory();
        _ = Factory.Server; // starts the host: runs the migrations
    }

    public async Task DisposeAsync()
    {
        await Factory.DisposeAsync();
        await _postgres.DisposeAsync();
        if (Directory.Exists(_mailDirectory))
        {
            Directory.Delete(_mailDirectory, recursive: true);
        }
    }
}

[CollectionDefinition(Name)]
public sealed class ApiTestGroup : ICollectionFixture<ApiFixture>
{
    public const string Name = "api";
}
