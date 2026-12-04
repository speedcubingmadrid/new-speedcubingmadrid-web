using System.Text.Json;
using Ams.Messaging.Contracts;
using Ams.Messaging.Domain;
using Ams.Messaging.Infrastructure;
using Hangfire;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.Messaging.Application;

/// <summary>A transient send failure: thrown so Hangfire retries the job. Carries the inner exception type name only.</summary>
internal sealed class EmailSendFailedException(string errorType) : Exception($"Sending the e-mail failed ({errorType}).");

/// <summary>
/// Hangfire job that renders and sends one queued e-mail. Transport errors are retried (5 attempts in total with growing
/// delays); a missing template or a render error is permanent and marks the row <c>failed</c> at once. Logs and
/// <c>last_error</c> hold exception type names only, never addresses, subjects or values.
/// </summary>
internal sealed partial class SendEmailJob(
    MessagingDbContext db,
    EmailRenderer renderer,
    IEmailTransport transport,
    TimeProvider time,
    ILogger<SendEmailJob> logger)
{
    /// <summary>Total attempts (first try plus four retries, matching <see cref="AutomaticRetryAttribute.Attempts"/>).</summary>
    public const int MaxAttempts = 5;

    [AutomaticRetry(Attempts = MaxAttempts - 1, DelaysInSeconds = [30, 120, 600, 3600], OnAttemptsExceeded = AttemptsExceededAction.Fail)]
    public Task RunAsync(Guid emailId, CancellationToken cancellationToken) => AttemptAsync(emailId, singleAttempt: false, cancellationToken);

    /// <param name="emailId">Row of <c>messaging.email_log</c>.</param>
    /// <param name="singleAttempt">No retries follow (inline mode): a transport failure marks the row failed at once.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task AttemptAsync(Guid emailId, bool singleAttempt, CancellationToken cancellationToken)
    {
        // One sender per row at a time: a transaction-scoped advisory lock (released on commit/rollback or when the connection
        // drops) so a double dispatch (Hangfire retry plus the sweeper, two workers) cannot both see "queued" and both send.
        // A loser returns at once; the winner's outcome (sent/failed/retry) decides what happens next.
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        var lockKey = "email:" + emailId.ToString("N");
        var locked = await db.Database
            .SqlQuery<bool>($"SELECT pg_try_advisory_xact_lock(hashtext({lockKey})) AS \"Value\"")
            .SingleAsync(cancellationToken);
        if (!locked)
        {
            LogBusy(emailId);
            return;
        }

        try
        {
            await AttemptLockedAsync(emailId, singleAttempt, cancellationToken);
        }
        catch (EmailSendFailedException)
        {
            await transaction.CommitAsync(cancellationToken); // keeps attempts and last_error; Hangfire retries
            throw;
        }

        await transaction.CommitAsync(cancellationToken);
    }

    private async Task AttemptLockedAsync(Guid emailId, bool singleAttempt, CancellationToken cancellationToken)
    {
        var row = await db.EmailLog.FirstOrDefaultAsync(e => e.Id == emailId, cancellationToken);
        if (row is null)
        {
            LogMissing(emailId);
            return;
        }

        if (row.Status != EmailStatus.Queued)
        {
            return; // Already sent (a retry after a lost acknowledgement) or closed.
        }

        row.Attempts++;
        try
        {
            var rendered = await renderer.RenderAsync(row.Template, row.Subject, ModelJson.Deserialize(row.ModelJson), cancellationToken);
            var recipients = JsonSerializer.Deserialize<string[]>(row.Recipients) ?? [];
            await transport.SendAsync(new EmailMessage(recipients, rendered.Subject, rendered.Text, rendered.Html, row.ReplyTo), cancellationToken);
        }
        catch (Exception ex) when (ex is TemplateNotFoundException or TemplateRenderException or JsonException)
        {
            await FailAsync(row, ex.GetType().Name, cancellationToken);
            LogPermanent(row.Id, row.Template, ex.Message);
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var type = ex.GetType().Name;
            if (singleAttempt || row.Attempts >= MaxAttempts)
            {
                await FailAsync(row, type, cancellationToken);
                LogGaveUp(row.Id, row.Template, row.Attempts, type);
                return;
            }

            row.LastError = type;
            await db.SaveChangesAsync(cancellationToken);
            LogRetry(row.Id, row.Template, row.Attempts, type);
            throw new EmailSendFailedException(type);
        }

        row.Status = EmailStatus.Sent;
        row.SentAt = time.GetUtcNow();
        // Content is only needed to (re)try sending: once delivered the row keeps no subject, model or reply-to (data minimisation).
        row.Subject = string.Empty;
        row.ModelJson = "{}";
        row.ReplyTo = null;
        row.LastError = null;
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task FailAsync(EmailLog row, string errorType, CancellationToken cancellationToken)
    {
        row.Status = EmailStatus.Failed;
        row.LastError = errorType;
        await db.SaveChangesAsync(cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "E-mail {EmailId} is being sent by another worker; skipped")]
    private partial void LogBusy(Guid emailId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "E-mail {EmailId} no longer exists; nothing to send")]
    private partial void LogMissing(Guid emailId);

    [LoggerMessage(Level = LogLevel.Error, Message = "E-mail {EmailId} ({Template}) cannot be rendered: {Detail}")]
    private partial void LogPermanent(Guid emailId, string template, string detail);

    [LoggerMessage(Level = LogLevel.Error, Message = "E-mail {EmailId} ({Template}) failed after {Attempts} attempt(s) ({ErrorType}); giving up")]
    private partial void LogGaveUp(Guid emailId, string template, int attempts, string errorType);

    [LoggerMessage(Level = LogLevel.Warning, Message = "E-mail {EmailId} ({Template}) attempt {Attempts} failed ({ErrorType}); will retry")]
    private partial void LogRetry(Guid emailId, string template, int attempts, string errorType);
}
