using System.Text.Json;
using Ams.SharedKernel.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ams.SharedKernel.Outbox;

/// <summary>Turns a stored <see cref="OutboxMessage"/> back into a domain event and publishes it.</summary>
public static class OutboxMessageHandler
{
    public static async Task HandleAsync(OutboxMessage message, IDomainEventPublisher publisher, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(publisher);

        var type = Type.GetType(message.Type, throwOnError: false)
            ?? throw new InvalidOperationException($"Unknown outbox event type '{message.Type}'.");
        var domainEvent = JsonSerializer.Deserialize(message.Payload, type) as IDomainEvent
            ?? throw new InvalidOperationException($"Outbox message {message.Id} could not be deserialized.");
        await publisher.PublishAsync(domainEvent, cancellationToken);
    }
}

/// <summary>Polls every registered module outbox and publishes pending events (D-005).</summary>
public sealed partial class OutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    IOptions<OutboxOptions> options,
    TimeProvider time,
    ILogger<OutboxDispatcher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogCycleFailed(ex);
            }

            try
            {
                await Task.Delay(options.Value.PollInterval, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>One pass over all stores, draining each until no pending message is left. Returns the number of messages handled.</summary>
    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var total = 0;
        await using var scope = scopeFactory.CreateAsyncScope();
        var publisher = scope.ServiceProvider.GetRequiredService<IDomainEventPublisher>();

        foreach (var store in scope.ServiceProvider.GetServices<IOutboxStore>())
        {
            int handled;
            do
            {
                handled = await store.ProcessBatchAsync(
                    (message, ct) => OutboxMessageHandler.HandleAsync(message, publisher, ct),
                    options.Value,
                    time,
                    cancellationToken);
                total += handled;
            }
            while (handled >= options.Value.BatchSize);

        }

        return total;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox dispatch cycle failed")]
    private partial void LogCycleFailed(Exception ex);
}
