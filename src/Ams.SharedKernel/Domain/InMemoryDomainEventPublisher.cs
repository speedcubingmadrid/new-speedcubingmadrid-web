using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.SharedKernel.Domain;

/// <summary>
/// Dispatches an event to every registered <see cref="IDomainEventHandler{TEvent}"/> of its exact type,
/// sequentially and in DI registration order. A handler exception stops the dispatch and propagates
/// (the outbox then retries the whole event, so handlers must be idempotent).
/// </summary>
public sealed class InMemoryDomainEventPublisher(IServiceProvider services) : IDomainEventPublisher
{
    private static readonly ConcurrentDictionary<Type, (Type HandlerType, MethodInfo Method)> Cache = new();

    public async Task PublishAsync(IDomainEvent domainEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        var (handlerType, method) = Cache.GetOrAdd(domainEvent.GetType(), static eventType =>
        {
            var type = typeof(IDomainEventHandler<>).MakeGenericType(eventType);
            return (type, type.GetMethod(nameof(IDomainEventHandler<IDomainEvent>.HandleAsync))!);
        });

        foreach (var handler in services.GetServices(handlerType))
        {
            Task task;
            try
            {
                task = (Task)method.Invoke(handler, [domainEvent, cancellationToken])!;
            }
            catch (TargetInvocationException ex) when (ex.InnerException is not null)
            {
                // A handler that throws before its first await surfaces wrapped; unwrap it.
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }

            await task.ConfigureAwait(false);
        }
    }
}
