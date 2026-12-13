using Ams.Google;
using Ams.Messaging.Contracts;
using Ams.Messaging.Domain;
using Ams.Messaging.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace Ams.Messaging.Application;

internal sealed record ParsedBounce(string Recipient, string? Status, bool Permanent);

/// <summary>Reads the failed recipients of a delivery-failure notice (RFC 3464 <c>message/delivery-status</c>, or Gmail's <c>X-Failed-Recipients</c>).</summary>
internal static class BounceParser
{
    public static IReadOnlyList<ParsedBounce> Parse(MimeMessage notice)
    {
        ArgumentNullException.ThrowIfNull(notice);
        var found = new Dictionary<string, ParsedBounce>(StringComparer.Ordinal);
        foreach (var report in notice.BodyParts.OfType<MessageDeliveryStatus>())
        {
            // The first group is about the message; the next ones are one per recipient.
            foreach (var group in report.StatusGroups.Skip(1))
            {
                var action = group["Action"]?.Trim().ToLowerInvariant();
                if (action is not null and not "failed")
                {
                    continue; // delayed, delivered, relayed, expanded: not a bounce
                }

                var recipient = AddressOf(group["Final-Recipient"] ?? group["Original-Recipient"]);
                if (recipient is null)
                {
                    continue;
                }

                var status = group["Status"]?.Trim();
                found[recipient] = new ParsedBounce(recipient, status, status is null || status.StartsWith('5'));
            }
        }

        if (found.Count == 0 && notice.Headers["X-Failed-Recipients"] is { Length: > 0 } failed)
        {
            foreach (var part in failed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (AddressOf(part) is { } recipient)
                {
                    found[recipient] = new ParsedBounce(recipient, null, true);
                }
            }
        }

        return [.. found.Values];
    }

    /// <summary><c>rfc822; Ana@Example.org</c> or a bare address → <c>ana@example.org</c>; null when it is not an address.</summary>
    private static string? AddressOf(string? field)
    {
        if (string.IsNullOrWhiteSpace(field))
        {
            return null;
        }

        var value = field.Contains(';', StringComparison.Ordinal) ? field[(field.IndexOf(';', StringComparison.Ordinal) + 1)..] : field;
        value = value.Trim().Trim('<', '>').Trim().ToLowerInvariant();
        return value.Length is > 3 and <= 254 && value.Contains('@', StringComparison.Ordinal) && !value.Any(char.IsWhiteSpace) ? value : null;
    }
}

/// <summary>
/// Hourly job (M2.10): reads the delivery-failure notices that reached the sender's mailbox (<see cref="MailOptions.From"/>,
/// scope <c>gmail.readonly</c>) and stores the failed addresses in <c>messaging.email_bounces</c>. Each notice is read once.
/// Rows older than <see cref="RetentionDays"/> are deleted. Does nothing unless the Gmail transport is active.
/// </summary>
internal sealed partial class BounceReader(
    MessagingDbContext db,
    IGmailClient gmail,
    MailOptions options,
    TimeProvider time,
    ILogger<BounceReader> logger) : IEmailBounceJob
{
    /// <summary>Gmail search for bounce notices; 3 days so a missed run (deploy, outage) is caught up.</summary>
    public const string Query = "from:(mailer-daemon OR postmaster) newer_than:3d";

    public const int MaxPerRun = 100;

    public const int RetentionDays = 365;

    public async Task<int> ReadBouncesAsync(CancellationToken cancellationToken = default)
    {
        if (!string.Equals(options.Transport, MailOptions.GmailTransport, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        var now = time.GetUtcNow();
        var cutoff = now - TimeSpan.FromDays(RetentionDays);
        await db.EmailBounces.Where(b => b.CreatedAt < cutoff).ExecuteDeleteAsync(cancellationToken);

        var ids = await gmail.ListMessageIdsAsync(options.From, Query, MaxPerRun, cancellationToken);
        if (ids.Count == 0)
        {
            return 0;
        }

        var known = await db.EmailBounces.Where(b => ids.Contains(b.GmailMessageId)).Select(b => b.GmailMessageId).Distinct().ToListAsync(cancellationToken);
        var recipients = 0;
        foreach (var id in ids.Except(known))
        {
            var raw = await gmail.GetRawMessageAsync(options.From, id, cancellationToken);
            MimeMessage notice;
            using (var stream = new MemoryStream(raw))
            {
                notice = await MimeMessage.LoadAsync(stream, cancellationToken);
            }

            var bounced = notice.Date == DateTimeOffset.MinValue ? now : notice.Date;
            var parsed = BounceParser.Parse(notice);
            if (parsed.Count == 0)
            {
                LogUnparsed(id);
                db.EmailBounces.Add(New(id, null, null, false, bounced, now));
            }

            foreach (var bounce in parsed)
            {
                db.EmailBounces.Add(New(id, bounce.Recipient, bounce.Status, bounce.Permanent, bounced, now));
                recipients++;
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        if (recipients > 0)
        {
            LogRead(recipients);
        }

        return recipients;
    }

    private static EmailBounce New(string id, string? recipient, string? status, bool permanent, DateTimeOffset bouncedAt, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        GmailMessageId = id,
        Recipient = recipient,
        Status = status,
        Permanent = permanent,
        BouncedAt = bouncedAt,
        CreatedAt = now,
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Bounce reader: {Count} failed recipient(s) recorded")]
    private partial void LogRead(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Bounce reader: notice {GmailId} has no readable failed recipient")]
    private partial void LogUnparsed(string gmailId);
}
