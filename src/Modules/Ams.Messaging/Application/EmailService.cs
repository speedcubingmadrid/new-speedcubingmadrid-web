using System.Text.Json;
using Ams.Messaging.Contracts;
using Ams.Messaging.Domain;
using Ams.Messaging.Infrastructure;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Ams.Messaging.Application;

/// <summary>Hands a persisted e-mail over to whatever sends it: a Hangfire job, or the calling thread when Hangfire is off.</summary>
internal interface IEmailDispatcher
{
    Task DispatchAsync(Guid emailId, CancellationToken cancellationToken);
}

/// <summary>Production dispatcher: one Hangfire job per e-mail on the <c>default</c> queue (retries in <see cref="SendEmailJob"/>).</summary>
internal sealed class HangfireEmailDispatcher(IBackgroundJobClient jobs) : IEmailDispatcher
{
    public Task DispatchAsync(Guid emailId, CancellationToken cancellationToken)
    {
        jobs.Enqueue<SendEmailJob>(job => job.RunAsync(emailId, CancellationToken.None));
        return Task.CompletedTask;
    }
}

/// <summary>
/// Used when <c>Hangfire:Enabled=false</c> (integration tests, tools): the mail is rendered and sent before
/// <see cref="IEmailService.EnqueueAsync"/> returns, with a single attempt. A failure marks the row <c>failed</c>; it is
/// never thrown at the caller (a mail problem must not break the flow that queued it).
/// </summary>
internal sealed partial class InlineEmailDispatcher(IServiceProvider services, ILogger<InlineEmailDispatcher> logger) : IEmailDispatcher
{
    public async Task DispatchAsync(Guid emailId, CancellationToken cancellationToken)
    {
        try
        {
            // The caller's scope may already hold a tracked copy of the row; a fresh scope reads the committed state.
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<SendEmailJob>().AttemptAsync(emailId, singleAttempt: true, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogInlineFailed(ex.GetType().Name);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Sending an e-mail inline failed ({ErrorType})")]
    private partial void LogInlineFailed(string errorType);
}

/// <summary><see cref="IEmailService"/>: persists the e-mail in <c>messaging.email_log</c>, then dispatches it.</summary>
internal sealed partial class EmailService(
    MessagingDbContext db,
    IEmailDispatcher dispatcher,
    TimeProvider time,
    ILogger<EmailService> logger) : IEmailService
{
    private const string UniqueViolation = "23505";

    public async Task<bool> EnqueueAsync(TemplatedEmail email, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(email);
        if (string.IsNullOrWhiteSpace(email.Template) || email.To.Count == 0 || email.To.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("An e-mail needs a template and at least one recipient.", nameof(email));
        }

        var key = string.IsNullOrWhiteSpace(email.DeduplicationKey) ? null : email.DeduplicationKey;
        if (key is not null && await db.EmailLog.AnyAsync(e => e.DeduplicationKey == key, cancellationToken))
        {
            LogDeduplicated(email.Template);
            return false;
        }

        var row = new EmailLog
        {
            Id = Guid.CreateVersion7(),
            Template = email.Template,
            Category = email.Category,
            AccountId = email.AccountId,
            Recipients = JsonSerializer.Serialize(email.To.Select(a => a.Trim())),
            Subject = email.Subject,
            ReplyTo = email.ReplyTo,
            ModelJson = ModelJson.Serialize(email.Model),
            Status = EmailStatus.Queued,
            DeduplicationKey = key,
            CreatedAt = time.GetUtcNow(),
        };
        db.EmailLog.Add(row);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (key is not null && ex.InnerException is PostgresException { SqlState: UniqueViolation })
        {
            // Lost a race with a concurrent enqueue of the same key.
            db.Entry(row).State = EntityState.Detached;
            LogDeduplicated(email.Template);
            return false;
        }

        await dispatcher.DispatchAsync(row.Id, cancellationToken);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "E-mail '{Template}' not queued: its deduplication key was already used")]
    private partial void LogDeduplicated(string template);
}
