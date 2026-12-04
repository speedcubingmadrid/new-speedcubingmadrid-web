using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Ams.SharedKernel.Outbox;

public sealed class OutboxOptions
{
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    public int BatchSize { get; set; } = 20;

    public int MaxAttempts { get; set; } = 5;
}

/// <summary>The outbox of one module (D-005). The dispatcher iterates every registered store.</summary>
public interface IOutboxStore
{
    /// <summary>Module schema, used for logging.</summary>
    string Name { get; }

    /// <summary>
    /// Locks a batch of pending messages (<c>FOR UPDATE SKIP LOCKED</c>), runs <paramref name="handler"/> on each,
    /// marks successes as processed and failures with attempts/error (dead-lettering after the maximum), then commits.
    /// </summary>
    /// <returns>Number of messages picked up.</returns>
    Task<int> ProcessBatchAsync(
        Func<OutboxMessage, CancellationToken, Task> handler,
        OutboxOptions options,
        TimeProvider time,
        CancellationToken cancellationToken);
}

internal sealed class EfOutboxStore<TContext>(TContext db, string schema) : IOutboxStore
    where TContext : DbContext
{
    public string Name => schema;

    public async Task<int> ProcessBatchAsync(
        Func<OutboxMessage, CancellationToken, Task> handler,
        OutboxOptions options,
        TimeProvider time,
        CancellationToken cancellationToken)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);

        // The schema comes from the module registration (a constant), never from user input.
#pragma warning disable EF1002
        var messages = await db.Set<OutboxMessage>()
            .FromSqlRaw(
                $"""
                SELECT * FROM "{schema}".outbox_messages
                WHERE processed_at IS NULL AND NOT dead_lettered
                ORDER BY occurred_at
                LIMIT {options.BatchSize}
                FOR UPDATE SKIP LOCKED
                """)
            .ToListAsync(cancellationToken);
#pragma warning restore EF1002

        foreach (var message in messages)
        {
            try
            {
                await handler(message, cancellationToken);
                message.ProcessedAt = time.GetUtcNow();
                message.Error = null;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                message.Attempts++;
                message.Error = ex.Message.Length > 2000 ? ex.Message[..2000] : ex.Message;
                message.DeadLettered = message.Attempts >= options.MaxAttempts;
            }
        }

        await db.SaveChangesAsync(CancellationToken.None);
        await transaction.CommitAsync(CancellationToken.None);
        return messages.Count;
    }
}

/// <summary>Moves the events raised by tracked aggregates into the module outbox, inside the same SaveChanges.</summary>
public sealed class DomainEventsToOutboxInterceptor : SaveChangesInterceptor
{
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Collect(eventData.Context);
        return base.SavingChanges(eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
        DbContextEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Collect(eventData.Context);
        return base.SavingChangesAsync(eventData, result, cancellationToken);
    }

    private static void Collect(DbContext? context)
    {
        if (context is null)
        {
            return;
        }

        var aggregates = context.ChangeTracker.Entries<Domain.IHasDomainEvents>()
            .Select(e => e.Entity)
            .Where(a => a.DomainEvents.Count > 0)
            .ToList();

        foreach (var aggregate in aggregates)
        {
            foreach (var domainEvent in aggregate.DomainEvents)
            {
                context.Set<OutboxMessage>().Add(OutboxMessage.From(domainEvent));
            }

            aggregate.ClearDomainEvents();
        }
    }
}
