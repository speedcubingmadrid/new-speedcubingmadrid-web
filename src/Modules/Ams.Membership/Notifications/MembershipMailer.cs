using Ams.Identity.Contracts;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.Messaging.Contracts;
using Ams.SharedKernel.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ams.Membership.Notifications;

/// <summary>
/// Queues the membership e-mails (M3.9) through <see cref="IEmailService"/>, templates <c>membership/{name}</c>. Recipients
/// follow <see cref="NotificationRecipientsRule"/>: a minor's mails go to the guardian address stored in <c>members</c>
/// and to every guardian account of the minor (plus the member from 14 on when they have their own access); adults get them
/// at their own address. Every mail carries a
/// deduplication key derived from stable ids (Stripe invoice, period, checkout session), so a retried webhook or a re-run job
/// never sends twice. Nothing here logs addresses or names.
/// </summary>
internal sealed partial class MembershipMailer(
    IEmailService email,
    IIdentityApi identity,
    MembershipDbContext db,
    IOptions<AppOptions> app,
    IOptions<MembershipMailOptions> options,
    TimeProvider time,
    ILogger<MembershipMailer> logger)
{
    public const string Category = "membership";

    private string BaseUrl => app.Value.PublicBaseUrl.TrimEnd('/');

    public async Task<bool> WelcomeAsync(Guid accountId, string invoiceId, Payment payment, DateTimeOffset periodStart, DateTimeOffset periodEnd, CancellationToken ct)
    {
        var audience = await ResolveAsync(accountId, ct);
        if (audience is null)
        {
            return false;
        }

        // The sign-up confirmation mail already went out at registration; this one only repeats the link when it is still pending
        // (adults only: a minor's mail goes to the guardian, who cannot confirm the member's address).
        var confirmLink = audience.IsMinor ? null : await identity.CreateEmailConfirmationLinkAsync(accountId, ct);
        return await SendAsync(
            audience,
            "welcome",
            "Ya eres socio de la AMS",
            $"welcome:{invoiceId}",
            new Dictionary<string, object?>
            {
                ["amount"] = MailFormat.Amount(payment.AmountGross, payment.Currency),
                ["period_start"] = MailFormat.Date(periodStart),
                ["period_end"] = MailFormat.Date(periodEnd),
                ["has_receipt"] = payment.ReceiptUrl is not null,
                ["receipt_url"] = payment.ReceiptUrl ?? string.Empty,
                ["has_confirm_link"] = confirmLink is not null,
                ["confirm_email_url"] = confirmLink ?? string.Empty,
            },
            ct);
    }

    public async Task<bool> RenewalReceiptAsync(Guid accountId, string invoiceId, Payment payment, DateTimeOffset periodEnd, CancellationToken ct)
    {
        var audience = await ResolveAsync(accountId, ct);
        return audience is not null && await SendAsync(
            audience,
            "renewal-receipt",
            "Hemos renovado tu cuota de socio",
            $"renewal-receipt:{invoiceId}",
            new Dictionary<string, object?>
            {
                ["amount"] = MailFormat.Amount(payment.AmountGross, payment.Currency),
                ["period_end"] = MailFormat.Date(periodEnd),
                ["has_receipt"] = payment.ReceiptUrl is not null,
                ["receipt_url"] = payment.ReceiptUrl ?? string.Empty,
            },
            ct);
    }

    /// <param name="kind">Automatic charge, or an invitation to renew (nothing will be charged).</param>
    /// <param name="amount">Amount of the member's last payment, when there is one (shown as "the fee").</param>
    public async Task<bool> RenewalNoticeAsync(Guid accountId, Guid periodId, RenewalNoticeKind kind, DateTimeOffset periodEnd, decimal? amount, string currency, CancellationToken ct)
    {
        var audience = await ResolveAsync(accountId, ct);
        var auto = kind == RenewalNoticeKind.AutoCharge;
        return audience is not null && await SendAsync(
            audience,
            "renewal-notice",
            auto ? "Tu cuota de socio se renovará pronto" : "Tu cuota de socio termina pronto",
            $"renewal-notice:{periodId}",
            new Dictionary<string, object?>
            {
                ["auto_charge"] = auto,
                ["period_end"] = MailFormat.Date(periodEnd),
                ["has_amount"] = amount is not null,
                ["amount"] = amount is { } value ? MailFormat.Amount(value, currency) : string.Empty,
            },
            ct);
    }

    public async Task<bool> PaymentFailedAsync(Guid accountId, string invoiceId, CancellationToken ct)
    {
        var audience = await ResolveAsync(accountId, ct);
        return audience is not null && await SendAsync(
            audience,
            "payment-failed",
            "No hemos podido cobrar tu cuota de socio",
            $"payment-failed:{invoiceId}",
            [],
            ct);
    }

    public async Task<bool> CancellationScheduledAsync(Guid accountId, string dedupSuffix, DateTimeOffset? endsAt, CancellationToken ct)
    {
        var audience = await ResolveAsync(accountId, ct);
        return audience is not null && await SendAsync(
            audience,
            "cancellation-scheduled",
            "Hemos programado la baja de tu cuota",
            $"cancellation-scheduled:{dedupSuffix}",
            new Dictionary<string, object?>
            {
                ["has_end_date"] = endsAt is not null,
                ["end_date"] = endsAt is { } end ? MailFormat.Date(end) : string.Empty,
            },
            ct);
    }

    public async Task<bool> ReactivatedAsync(Guid accountId, string dedupSuffix, CancellationToken ct)
    {
        var audience = await ResolveAsync(accountId, ct);
        return audience is not null && await SendAsync(
            audience,
            "reactivated",
            "Tu cuota de socio sigue activa",
            $"reactivated:{dedupSuffix}",
            [],
            ct);
    }

    public async Task<bool> EndedAsync(Guid accountId, Guid periodId, DateTimeOffset endedAt, CancellationToken ct)
    {
        var audience = await ResolveAsync(accountId, ct);
        return audience is not null && await SendAsync(
            audience,
            "ended",
            "Tu cuota de socio ha terminado",
            $"ended:{periodId}",
            new Dictionary<string, object?> { ["end_date"] = MailFormat.Date(endedAt) },
            ct);
    }

    /// <param name="after7Days">False: the 24-hour reminder; true: the 7-day one.</param>
    public async Task<bool> AbandonedCheckoutAsync(Guid accountId, string sessionId, bool after7Days, CancellationToken ct)
    {
        var audience = await ResolveAsync(accountId, ct);
        return audience is not null && await SendAsync(
            audience,
            "abandoned-checkout",
            after7Days ? "¿Sigues queriendo hacerte socio de la AMS?" : "Tu pago de socio se quedó a medias",
            after7Days ? $"abandoned-7d:{sessionId}" : $"abandoned-24h:{sessionId}",
            new Dictionary<string, object?> { ["after_7_days"] = after7Days },
            ct);
    }

    /// <summary>Tells a member who turned 18 that the payments stay in the guardian's name. Goes to the member only.</summary>
    public async Task<bool> AdultPayerNoticeAsync(Guid accountId, CancellationToken ct)
    {
        var info = await identity.GetMailInfoAsync(accountId, ct);
        if (info is not { HasOwnAccess: true, Email: { Length: > 0 } address })
        {
            LogNoRecipient("adult-payer-notice");
            return false;
        }

        var audience = new Audience([address], info.FirstName, IsMinor: false, accountId);
        return await SendAsync(
            audience,
            "adult-payer-notice",
            "Ya eres mayor de edad: revisa los datos de pago de tu cuota",
            $"adult-payer:{accountId}",
            [],
            ct);
    }

    /// <summary>The board's daily summary. Skipped (logged) when <c>Membership:BoardEmail</c> is empty.</summary>
    public async Task<bool> BoardSummaryAsync(DateOnly day, BoardSummaryCounts counts, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(counts);
        var board = options.Value.BoardEmail?.Trim();
        if (string.IsNullOrEmpty(board))
        {
            LogBoardEmailMissing();
            return false;
        }

        var model = new Dictionary<string, object?>
        {
            ["date"] = MailFormat.Date(day),
            ["new_members"] = counts.NewMembers,
            ["renewals"] = counts.Renewals,
            ["ended"] = counts.Ended,
            ["payment_failures"] = counts.PaymentFailures,
        };
        return await email.EnqueueAsync(
            new TemplatedEmail(
                "membership/board-daily-summary",
                [board],
                "Resumen diario de socios: " + MailFormat.Date(day),
                model,
                Category: Category,
                DeduplicationKey: $"board-summary:{day:yyyy-MM-dd}"),
            ct);
    }

    // ---- internals ----

    private sealed record Audience(IReadOnlyList<string> To, string FirstName, bool IsMinor, Guid? AccountId = null);

    /// <summary>Applies <see cref="NotificationRecipientsRule"/>; null (and a log line) when nobody can be written to.</summary>
    private async Task<Audience?> ResolveAsync(Guid accountId, CancellationToken ct)
    {
        var info = await identity.GetMailInfoAsync(accountId, ct);
        if (info is null)
        {
            LogNoRecipient("account-missing");
            return null;
        }

        var age = await identity.GetAgeAsync(accountId, ct);
        var recipients = age is null ? NotificationRecipients.Member : NotificationRecipientsRule.For(age, info.HasOwnAccess);
        var guardianEmail = recipients.HasFlag(NotificationRecipients.Guardian)
            ? await db.Members.AsNoTracking().Where(m => m.AccountId == accountId).Select(m => m.GuardianEmail).FirstOrDefaultAsync(ct)
            : null;

        var to = new List<string>(4);
        void Add(string? address)
        {
            if (!string.IsNullOrWhiteSpace(address) && !to.Contains(address.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                to.Add(address.Trim());
            }
        }

        if (recipients.HasFlag(NotificationRecipients.Guardian))
        {
            // Every guardian with an account (phase 1b), plus the guardian e-mail declared in the member data.
            foreach (var guardian in info.GuardianEmails ?? [])
            {
                Add(guardian);
            }

            Add(guardianEmail);
        }

        if (recipients.HasFlag(NotificationRecipients.Member))
        {
            Add(info.Email);
        }

        if (to.Count == 0)
        {
            LogNoRecipient("no-address");
            return null;
        }

        return new Audience(to, info.FirstName, age?.IsMinor ?? false, accountId);
    }

    private async Task<bool> SendAsync(Audience audience, string name, string subject, string dedupKey, Dictionary<string, object?> extra, CancellationToken ct)
    {
        var model = new Dictionary<string, object?>(extra)
        {
            ["first_name"] = audience.FirstName,
            ["is_minor"] = audience.IsMinor,
            ["account_url"] = BaseUrl + "/cuenta?tab=socio",
            ["join_url"] = BaseUrl + "/hazte-socio",
            ["checkout_url"] = BaseUrl + "/hazte-socio?step=pago",
        };
        var queued = await email.EnqueueAsync(
            new TemplatedEmail("membership/" + name, audience.To, subject, model, audience.AccountId, Category, DeduplicationKey: dedupKey),
            ct);
        LogQueued(name, queued);
        return queued;
    }

    /// <summary>Madrid-today, shared with the jobs so the board summary and its dedup key agree.</summary>
    public DateOnly Today => MadridTime.DateOf(time.GetUtcNow());

    [LoggerMessage(Level = LogLevel.Information, Message = "Membership e-mail {Template}: queued={Queued}")]
    private partial void LogQueued(string template, bool queued);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Membership e-mail skipped, no recipient ({Reason})")]
    private partial void LogNoRecipient(string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Membership:BoardEmail is not configured: the board daily summary is skipped")]
    private partial void LogBoardEmailMissing();
}
