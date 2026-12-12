using System.Text.Json;
using Ams.Messaging.Contracts;
using Ams.Messaging.Domain;
using Ams.Messaging.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ams.Messaging.Application;

/// <summary>Data-protection operations on <c>messaging.email_log</c> and <c>messaging.email_bounces</c> (<see cref="IMessagingApi"/>) and the retention job.</summary>
internal sealed partial class MessagingApi(
    MessagingDbContext db,
    IOptions<EmailRetentionOptions> retention,
    TimeProvider time,
    ILogger<MessagingApi> logger) : IMessagingApi, IEmailRetentionJob
{
    public async Task<IReadOnlyList<MailHistoryEntry>> GetAccountMailHistoryAsync(Guid accountId, CancellationToken cancellationToken = default) =>
        await db.EmailLog.AsNoTracking()
            .Where(e => e.AccountId == accountId)
            .OrderBy(e => e.CreatedAt)
            .Select(e => new MailHistoryEntry(e.Template, e.Category, e.Status, e.CreatedAt, e.SentAt))
            .ToListAsync(cancellationToken);

    public async Task<int> ScrubAccountAsync(Guid accountId, CancellationToken cancellationToken = default)
    {
        var now = time.GetUtcNow();
        var rows = await db.EmailLog.Where(e => e.AccountId == accountId && e.ScrubbedAt == null).ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            Blank(row, now);
            if (row.Status == EmailStatus.Queued)
            {
                row.Status = EmailStatus.Skipped;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        db.ChangeTracker.Clear();
        return rows.Count;
    }

    public async Task<int> ForgetBouncesAsync(Guid accountId, IReadOnlyCollection<string> addresses, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var address in addresses)
        {
            Add(wanted, address);
        }

        var logged = await db.EmailLog.AsNoTracking()
            .Where(e => e.AccountId == accountId && e.ScrubbedAt == null)
            .Select(e => e.Recipients)
            .ToListAsync(cancellationToken);
        foreach (var json in logged)
        {
            foreach (var address in JsonSerializer.Deserialize<string[]>(json) ?? [])
            {
                Add(wanted, address);
            }
        }

        if (wanted.Count == 0)
        {
            return 0;
        }

        // The recipient is encrypted with a random IV, so it cannot be matched in SQL: decrypt and compare here. The table
        // is small (only bounces, kept 365 days by the bounce reader).
        var rows = await db.EmailBounces.Where(b => b.Recipient != null).ToListAsync(cancellationToken);
        var matches = rows.Where(b => wanted.Contains(b.Recipient!)).ToList();
        if (matches.Count > 0)
        {
            db.EmailBounces.RemoveRange(matches);
            await db.SaveChangesAsync(cancellationToken);
        }

        db.ChangeTracker.Clear();
        return matches.Count;

        static void Add(HashSet<string> set, string? address)
        {
            if (!string.IsNullOrWhiteSpace(address))
            {
                set.Add(address.Trim());
            }
        }
    }

    public async Task<int> ScrubOldAsync(CancellationToken cancellationToken = default)
    {
        var options = retention.Value;
        if (!options.Enabled)
        {
            return 0;
        }

        var now = time.GetUtcNow();
        var cutoff = now - TimeSpan.FromDays(Math.Max(1, options.Days));
        var query = db.EmailLog.Where(e => e.ScrubbedAt == null && e.Status != EmailStatus.Queued && e.CreatedAt < cutoff);
        if (options.DryRun)
        {
            var wouldScrub = await query.CountAsync(cancellationToken);
            LogDryRun(wouldScrub);
            return wouldScrub;
        }

        var rows = await query.OrderBy(e => e.CreatedAt).Take(Math.Max(1, options.BatchSize)).ToListAsync(cancellationToken);
        foreach (var row in rows)
        {
            Blank(row, now);
        }

        await db.SaveChangesAsync(cancellationToken);
        if (rows.Count > 0)
        {
            LogScrubbed(rows.Count);
        }

        return rows.Count;
    }

    private static void Blank(EmailLog row, DateTimeOffset now)
    {
        row.Recipients = "[]";
        row.Subject = string.Empty;
        row.ReplyTo = null;
        row.ModelJson = "{}";
        row.ScrubbedAt = now;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "E-mail log retention: {Count} row(s) blanked")]
    private partial void LogScrubbed(int count);

    [LoggerMessage(Level = LogLevel.Information, Message = "E-mail log retention (dry run): {Count} row(s) would be blanked")]
    private partial void LogDryRun(int count);
}
