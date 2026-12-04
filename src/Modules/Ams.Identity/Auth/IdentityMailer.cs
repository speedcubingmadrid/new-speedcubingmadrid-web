using System.Threading.Channels;
using Ams.Messaging.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Ams.Identity.Auth;

/// <summary>
/// Hands the security e-mails to <see cref="IEmailService"/> (persistent queue, Hangfire, retries) off the request path,
/// so the response time does not depend on whether a mail is queued at all (non-enumeration, Q-001, D-024): the request
/// only writes to an in-memory channel; this service does the database insert. A graceful shutdown drains the channel
/// before the host stops, so mails are no longer lost on a normal restart (only a hard crash in the few milliseconds between
/// the response and the insert could lose one). Never logs addresses or bodies.
/// </summary>
internal sealed partial class IdentityMailer(IServiceScopeFactory scopes, ILogger<IdentityMailer> logger) : BackgroundService
{
    private const int InsertAttempts = 3;

    private readonly Channel<TemplatedEmail> _queue = Channel.CreateUnbounded<TemplatedEmail>();

    public void Enqueue(TemplatedEmail message) => _queue.Writer.TryWrite(message);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var message in _queue.Reader.ReadAllAsync(stoppingToken))
            {
                await QueueAsync(message, stoppingToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down: fall through to the drain.
        }

        while (_queue.Reader.TryRead(out var pending))
        {
            await QueueAsync(pending, CancellationToken.None);
        }
    }

    private async Task QueueAsync(TemplatedEmail message, CancellationToken cancellationToken)
    {
        for (var attempt = 1; attempt <= InsertAttempts; attempt++)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IEmailService>().EnqueueAsync(message, cancellationToken);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                if (attempt == InsertAttempts)
                {
                    LogQueueFailed(ex.GetType().Name);
                    return;
                }

                await Task.Delay(TimeSpan.FromSeconds(attempt), cancellationToken);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Queueing an identity e-mail failed ({ErrorType})")]
    private partial void LogQueueFailed(string errorType);
}
