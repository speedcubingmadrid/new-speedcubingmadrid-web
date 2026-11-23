using Ams.Messaging.Contracts;
using Ams.Messaging.Domain;
using Ams.Messaging.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.Messaging.Application;

/// <summary>
/// The <c>email-sweeper</c> job: hands rows that stayed <c>queued</c> back to the dispatcher. A fresh row (no attempt yet)
/// is orphaned after <see cref="FreshAge"/>; a row that already failed once waits for a Hangfire retry (30 s, 2 min, 10 min,
/// 1 h), so it is only swept once <see cref="RetryAge"/> has passed (all retries are over by then). Re-dispatching a row
/// whose job is in fact alive is harmless: <see cref="SendEmailJob"/> locks the row and skips it once it is not queued.
/// </summary>
internal sealed partial class EmailSweeper(MessagingDbContext db, IEmailDispatcher dispatcher, TimeProvider time, ILogger<EmailSweeper> logger) : IMessagingJobs
{
    public static readonly TimeSpan FreshAge = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan RetryAge = TimeSpan.FromHours(2);

    /// <summary>Rows handled per run (the next run picks up the rest).</summary>
    public const int BatchSize = 200;

    public async Task<int> SweepQueuedAsync(CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        var freshBefore = now - FreshAge;
        var retryBefore = now - RetryAge;
        var ids = await db.EmailLog.AsNoTracking()
            .Where(e => e.Status == EmailStatus.Queued
                && ((e.Attempts == 0 && e.CreatedAt < freshBefore) || (e.Attempts > 0 && e.CreatedAt < retryBefore)))
            .OrderBy(e => e.CreatedAt)
            .Select(e => e.Id)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);

        foreach (var id in ids)
        {
            await dispatcher.DispatchAsync(id, cancellationToken);
        }

        if (ids.Count > 0)
        {
            LogSwept(ids.Count);
        }

        return ids.Count;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "E-mail sweeper re-dispatched {Count} e-mail(s) stuck in the queue")]
    private partial void LogSwept(int count);
}
