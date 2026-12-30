using Ams.Identity.Contracts;
using Ams.Membership.Contracts;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.Membership.Notifications;
using Ams.SharedKernel.Outbox;
using Ams.Stripe;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.Membership.Billing;

/// <summary>How a webhook event ended up.</summary>
internal enum WebhookStatus
{
    /// <summary>Applied (or recorded, for events that need no change).</summary>
    Processed = 0,

    /// <summary>The event id was already processed: nothing was done again.</summary>
    Duplicate = 1,

    /// <summary>Not about membership (other <c>kind</c>, other type): stored and marked processed, no effect.</summary>
    Ignored = 2,

    /// <summary>The account in the metadata does not exist: stored and marked processed with a note, no effect.</summary>
    UnknownAccount = 3,
}

/// <summary>Result of <see cref="StripeWebhookProcessor.ProcessAsync"/>; <see cref="Note"/> is also stored in <c>stripe_events.error</c> when set.</summary>
internal sealed record WebhookResult(WebhookStatus Status, string? Note = null);

/// <summary>
/// Applies a verified Stripe event (M3.5). Used by <c>POST /webhooks/stripe</c> and, in-process, by the dev simulator.
/// <list type="number">
/// <item>Stores the event by its Stripe id (<c>stripe_events</c>); an id that is already processed is a replay and does nothing.
/// An id that exists but is not processed (an earlier attempt failed) is processed again.</item>
/// <item>Takes a per-event advisory lock, so two deliveries of the same event never run together.</item>
/// <item>Routes by type and by <c>metadata.kind</c> (only <c>membership</c>), re-reads the subscription / invoice / charge from
/// Stripe (the embedded object is never trusted, so delivery order does not matter) and applies the change in ONE transaction.</item>
/// <item>Marks <c>processed_at</c>; on an exception rolls everything back, stores the error and rethrows (the endpoint answers 500
/// and Stripe retries).</item>
/// </list>
/// </summary>
internal sealed partial class StripeWebhookProcessor(
    MembershipDbContext db,
    IStripeGateway stripe,
    IIdentityApi identity,
    MembershipMailer mailer,
    TimeProvider time,
    ILogger<StripeWebhookProcessor> logger)
{
    public const string MembershipKind = "membership";

    private const string UnknownAccountNote = "unknown_account";

    public async Task<WebhookResult> ProcessAsync(StripeWebhookEvent evt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(evt);
        var now = time.GetUtcNow();

        // Insert-if-absent: a unique violation would poison the DbContext, so use ON CONFLICT instead of catching it.
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"INSERT INTO membership.stripe_events (id, type, payload, received_at) VALUES ({evt.Id}, {evt.Type}, {evt.Payload}::jsonb, {now}) ON CONFLICT (id) DO NOTHING",
            cancellationToken);

        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock(hashtext({evt.Id}))", cancellationToken);
        var row = await db.StripeEvents.SingleAsync(e => e.Id == evt.Id, cancellationToken);
        if (row.ProcessedAt is not null)
        {
            LogDuplicate(evt.Id, evt.Type);
            return new WebhookResult(WebhookStatus.Duplicate);
        }

        try
        {
            var result = await ApplyAsync(evt, now, cancellationToken);
            row.ProcessedAt = now;
            row.Error = result.Note;
            await db.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            LogProcessed(evt.Id, evt.Type, result.Status);
            return result;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            await RecordFailureAsync(evt.Id, ex);
            LogFailed(ex, evt.Id, evt.Type);
            throw;
        }
    }

    private async Task RecordFailureAsync(string eventId, Exception exception)
    {
        try
        {
            var message = $"{exception.GetType().Name}: {exception.Message}";
            if (message.Length > 2000)
            {
                message = message[..2000];
            }

            await db.StripeEvents.Where(e => e.Id == eventId).ExecuteUpdateAsync(s => s.SetProperty(e => e.Error, message), CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRecordFailed(ex, eventId);
        }
    }

    private async Task<WebhookResult> ApplyAsync(StripeWebhookEvent evt, DateTimeOffset now, CancellationToken ct)
    {
        // Events that already carry a kind of another product are not ours. Invoice and charge events carry none: they are
        // routed after the re-fetch (the subscription's metadata decides).
        if (evt.Metadata.TryGetValue("kind", out var kind) && kind != MembershipKind)
        {
            return new WebhookResult(WebhookStatus.Ignored);
        }

        if (string.IsNullOrEmpty(evt.ObjectId))
        {
            return new WebhookResult(WebhookStatus.Ignored, "no_object_id");
        }

        return evt.Type switch
        {
            "checkout.session.completed" => await OnCheckoutCompletedAsync(evt.ObjectId, now, ct),
            "checkout.session.expired" => new WebhookResult(WebhookStatus.Processed), // The abandoned-checkout reminders come from the reminders job, not from this event.
            "invoice.paid" => await OnInvoicePaidAsync(evt.ObjectId, now, ct),
            "invoice.payment_failed" => await OnInvoicePaymentFailedAsync(evt.ObjectId, now, ct),
            "customer.subscription.updated" or "customer.subscription.deleted" => await OnSubscriptionChangedAsync(evt.ObjectId, evt.Id, now, ct),
            "charge.refunded" => await OnChargeRefundedAsync(evt.ObjectId, now, ct),
            _ => new WebhookResult(WebhookStatus.Ignored),
        };
    }

    // ---- handlers ----

    private async Task<WebhookResult> OnCheckoutCompletedAsync(string sessionId, DateTimeOffset now, CancellationToken ct)
    {
        var session = await stripe.GetCheckoutSessionAsync(sessionId, ct)
            ?? throw new InvalidOperationException("Checkout session not found at Stripe.");
        if (!IsMembership(session.Metadata))
        {
            return new WebhookResult(WebhookStatus.Ignored);
        }

        var accountId = await ResolveAccountAsync(session.Metadata, session.ClientReferenceId, ct);
        if (accountId is null)
        {
            LogUnknownAccount(sessionId);
            return new WebhookResult(WebhookStatus.UnknownAccount, UnknownAccountNote);
        }

        var member = await EnsureMemberAsync(accountId.Value, now, ct);
        if (member.StripeCustomerId is null && session.CustomerId is not null
            && !await db.Members.AnyAsync(m => m.StripeCustomerId == session.CustomerId, ct))
        {
            member.StripeCustomerId = session.CustomerId;
        }

        if (session.Status == "complete" && member.CheckoutSessionId == session.Id)
        {
            member.CheckoutSessionId = null;
        }

        member.UpdatedAt = now;

        if (session.SubscriptionId is not null)
        {
            var subscription = await stripe.GetSubscriptionAsync(session.SubscriptionId, ct)
                ?? throw new InvalidOperationException("Subscription not found at Stripe.");
            await UpsertSubscriptionAsync(accountId.Value, subscription, now, ct);
        }

        return new WebhookResult(WebhookStatus.Processed);
    }

    private async Task<WebhookResult> OnInvoicePaidAsync(string invoiceId, DateTimeOffset now, CancellationToken ct)
    {
        var invoice = await stripe.GetInvoiceAsync(invoiceId, ct) ?? throw new InvalidOperationException("Invoice not found at Stripe.");
        var resolved = await ResolveInvoiceSubscriptionAsync(invoice, ct);
        if (resolved.Result is { } early)
        {
            return early;
        }

        var (subscription, accountId) = (resolved.Subscription!, resolved.AccountId);
        var local = await UpsertSubscriptionAsync(accountId, subscription, now, ct);
        local.LastPaymentFailedAt = null;

        if (invoice.Status != "paid")
        {
            return new WebhookResult(WebhookStatus.Ignored, "invoice_not_paid");
        }

        if (invoice.AmountPaid <= 0)
        {
            // Zero-amount invoice (e.g. the trial of an invitation to renew): nothing was collected, no period.
            return new WebhookResult(WebhookStatus.Ignored, "zero_amount_invoice");
        }

        if (await db.Payments.AnyAsync(p => p.StripeInvoiceId == invoice.Id, ct))
        {
            return new WebhookResult(WebhookStatus.Processed, "already_applied");
        }

        var charge = invoice.ChargeId is null
            ? null
            : await stripe.GetChargeAsync(invoice.ChargeId, ct) ?? throw new InvalidOperationException("Charge not found at Stripe.");
        var balance = charge?.BalanceTransactionId is null
            ? null
            : await stripe.GetBalanceTransactionAsync(charge.BalanceTransactionId, ct)
                ?? throw new InvalidOperationException("Balance transaction not found at Stripe.");

        if (PaymentBuilder.IsCurrencyMismatch(invoice, charge, balance))
        {
            LogCurrencyMismatch(invoice.Id);
        }

        var payment = PaymentBuilder.Build(accountId, invoice, charge, balance, now);
        db.Payments.Add(payment);

        var existing = await db.Periods.AsNoTracking()
            .Where(p => p.AccountId == accountId)
            .Select(p => new PeriodSpan(p.StartsAt, p.EndsAt))
            .ToListAsync(ct);
        var plan = BillingPlanner.PlanPeriod(existing, invoice.PeriodStart ?? invoice.PaidAt ?? now, invoice.BillingReason);
        db.Periods.Add(new MembershipPeriod
        {
            Id = Guid.CreateVersion7(),
            AccountId = accountId,
            StartsAt = plan.StartsAt,
            EndsAt = plan.EndsAt,
            Cause = plan.Cause,
            PaymentId = payment.Id,
            CreatedAt = now,
        });

        var member = await EnsureMemberAsync(accountId, now, ct);
        member.Level ??= "socio";
        member.Source ??= BillingValues.SourceStripe;
        member.StripeCustomerId ??= subscription.CustomerId;
        member.HistoricalSince ??= MadridTime.DateOf(plan.StartsAt);
        member.CheckoutSessionId = null; // A paid invoice means the checkout is over.
        member.UpdatedAt = now;

        if (plan.Cause == BillingValues.CauseRenewal)
        {
            db.Set<OutboxMessage>().Add(OutboxMessage.From(new MembershipRenewed(now, accountId, plan.StartsAt, plan.EndsAt)));
            // Queued before the commit and keyed by the Stripe invoice: if the transaction fails, Stripe's retry hits the same key.
            await mailer.RenewalReceiptAsync(accountId, invoice.Id, payment, plan.EndsAt, ct);
        }
        else
        {
            db.Set<OutboxMessage>().Add(OutboxMessage.From(new MembershipStarted(now, accountId, plan.StartsAt, plan.EndsAt)));
            await mailer.WelcomeAsync(accountId, invoice.Id, payment, plan.StartsAt, plan.EndsAt, ct);
        }

        return new WebhookResult(WebhookStatus.Processed);
    }

    private async Task<WebhookResult> OnInvoicePaymentFailedAsync(string invoiceId, DateTimeOffset now, CancellationToken ct)
    {
        var invoice = await stripe.GetInvoiceAsync(invoiceId, ct) ?? throw new InvalidOperationException("Invoice not found at Stripe.");
        var resolved = await ResolveInvoiceSubscriptionAsync(invoice, ct);
        if (resolved.Result is { } early)
        {
            return early;
        }

        var local = await UpsertSubscriptionAsync(resolved.AccountId, resolved.Subscription!, now, ct);
        local.LastPaymentFailedAt = now;
        // One mail per invoice (Stripe retries the charge several times and fires the event each time).
        await mailer.PaymentFailedAsync(resolved.AccountId, invoice.Id, ct);
        return new WebhookResult(WebhookStatus.Processed);
    }

    private async Task<WebhookResult> OnSubscriptionChangedAsync(string subscriptionId, string eventId, DateTimeOffset now, CancellationToken ct)
    {
        var subscription = await stripe.GetSubscriptionAsync(subscriptionId, ct)
            ?? throw new InvalidOperationException("Subscription not found at Stripe.");
        if (!IsMembership(subscription.Metadata))
        {
            return new WebhookResult(WebhookStatus.Ignored);
        }

        var accountId = await ResolveAccountAsync(subscription.Metadata, null, ct);
        if (accountId is null)
        {
            LogUnknownAccount(subscriptionId);
            return new WebhookResult(WebhookStatus.UnknownAccount, UnknownAccountNote);
        }

        var before = await db.Subscriptions.AsNoTracking()
            .Where(s => s.StripeSubscriptionId == subscription.Id)
            .Select(s => (bool?)s.CancelAtPeriodEnd)
            .FirstOrDefaultAsync(ct);
        var local = await UpsertSubscriptionAsync(accountId.Value, subscription, now, ct);
        if (local.Status == "canceled" && local.EndedAt is null)
        {
            local.EndedAt = now;
        }

        if (before is { } was && was != local.CancelAtPeriodEnd)
        {
            // Keyed by the event id: the member may schedule and undo several times, each toggle deserves its mail.
            if (local.CancelAtPeriodEnd)
            {
                var endsAt = await db.Periods.AsNoTracking()
                    .Where(p => p.AccountId == accountId.Value && p.ClosedAt == null)
                    .OrderByDescending(p => p.EndsAt)
                    .Select(p => (DateTimeOffset?)p.EndsAt)
                    .FirstOrDefaultAsync(ct) ?? local.CurrentPeriodEnd;
                await mailer.CancellationScheduledAsync(accountId.Value, eventId, endsAt, ct);
            }
            else
            {
                await mailer.ReactivatedAsync(accountId.Value, eventId, ct);
            }

            LogCancelToggled(accountId.Value, local.CancelAtPeriodEnd);
        }

        // The period is closed at its original end by the membership-expire job, never here.
        return new WebhookResult(WebhookStatus.Processed);
    }

    private async Task<WebhookResult> OnChargeRefundedAsync(string chargeId, DateTimeOffset now, CancellationToken ct)
    {
        var payment = await db.Payments.FirstOrDefaultAsync(p => p.StripeChargeId == chargeId, ct);
        if (payment is null)
        {
            // Not a payment we recorded (another product, or never ours): nothing to update.
            return new WebhookResult(WebhookStatus.Ignored, "payment_not_found");
        }

        var charge = await stripe.GetChargeAsync(chargeId, ct) ?? throw new InvalidOperationException("Charge not found at Stripe.");

        var (refunded, status) = BillingPlanner.ApplyRefund(payment.AmountGross, charge.AmountRefunded / 100m, payment.Status);
        if (refunded > payment.RefundedAmount)
        {
            payment.RefundedAt = now;
        }

        payment.RefundedAmount = refunded;
        payment.Status = status;
        payment.UpdatedAt = now;
        // A refund does not end the membership: the board decides (spec).
        return new WebhookResult(WebhookStatus.Processed);
    }

    // ---- helpers ----

    private static bool IsMembership(IReadOnlyDictionary<string, string> metadata) =>
        metadata.TryGetValue("kind", out var kind) && kind == MembershipKind;

    private sealed record ResolvedInvoice(StripeSubscription? Subscription, Guid AccountId, WebhookResult? Result);

    /// <summary>Re-reads the subscription of an invoice and decides whether it is a membership one of a known account.</summary>
    private async Task<ResolvedInvoice> ResolveInvoiceSubscriptionAsync(StripeInvoice invoice, CancellationToken ct)
    {
        if (invoice.SubscriptionId is null)
        {
            return new ResolvedInvoice(null, default, new WebhookResult(WebhookStatus.Ignored, "not_a_subscription_invoice"));
        }

        var subscription = await stripe.GetSubscriptionAsync(invoice.SubscriptionId, ct)
            ?? throw new InvalidOperationException("Subscription not found at Stripe.");
        if (!IsMembership(subscription.Metadata))
        {
            return new ResolvedInvoice(null, default, new WebhookResult(WebhookStatus.Ignored));
        }

        var accountId = await ResolveAccountAsync(subscription.Metadata, null, ct);
        if (accountId is null)
        {
            LogUnknownAccount(invoice.SubscriptionId);
            return new ResolvedInvoice(null, default, new WebhookResult(WebhookStatus.UnknownAccount, UnknownAccountNote));
        }

        return new ResolvedInvoice(subscription, accountId.Value, null);
    }

    /// <summary>The account named by <c>account_id</c> (or the checkout's <c>client_reference_id</c>), when it exists.</summary>
    private async Task<Guid?> ResolveAccountAsync(IReadOnlyDictionary<string, string> metadata, string? clientReferenceId, CancellationToken ct)
    {
        var raw = metadata.TryGetValue("account_id", out var fromMetadata) ? fromMetadata : clientReferenceId;
        if (!Guid.TryParse(raw, out var accountId) || await identity.GetContactAsync(accountId, ct) is null)
        {
            return null;
        }

        return accountId;
    }

    private async Task<Member> EnsureMemberAsync(Guid accountId, DateTimeOffset now, CancellationToken ct)
    {
        var member = await db.Members.FirstOrDefaultAsync(m => m.AccountId == accountId, ct);
        if (member is null)
        {
            member = new Member { AccountId = accountId, CreatedAt = now, UpdatedAt = now };
            db.Members.Add(member);
        }

        return member;
    }

    private async Task<Subscription> UpsertSubscriptionAsync(Guid accountId, StripeSubscription remote, DateTimeOffset now, CancellationToken ct)
    {
        var local = await db.Subscriptions.FirstOrDefaultAsync(s => s.StripeSubscriptionId == remote.Id, ct);
        if (local is null)
        {
            local = new Subscription
            {
                Id = Guid.CreateVersion7(),
                AccountId = accountId,
                StripeSubscriptionId = remote.Id,
                StripeCustomerId = remote.CustomerId,
                CreatedAt = now,
            };
            db.Subscriptions.Add(local);
        }

        local.Status = remote.Status;
        local.CancelAtPeriodEnd = remote.CancelAtPeriodEnd;
        local.CurrentPeriodEnd = remote.CurrentPeriodEnd;
        local.EndedAt = remote.EndedAt;
        if (remote.Status is "active" or "trialing")
        {
            local.LastPaymentFailedAt = null;
        }

        local.UpdatedAt = now;
        return local;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Invoice {InvoiceId}: the balance transaction is in another currency than the charge; fee and net stored as Stripe reports them")]
    private partial void LogCurrencyMismatch(string invoiceId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stripe event {EventId} ({EventType}) processed: {Status}")]
    private partial void LogProcessed(string eventId, string eventType, WebhookStatus status);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stripe event {EventId} ({EventType}) already processed, skipped")]
    private partial void LogDuplicate(string eventId, string eventType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Stripe event {EventId} ({EventType}) failed; Stripe will retry")]
    private partial void LogFailed(Exception exception, string eventId, string eventType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Could not store the failure of Stripe event {EventId}")]
    private partial void LogRecordFailed(Exception exception, string eventId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stripe object {StripeObjectId} references an unknown account; event marked processed without effect")]
    private partial void LogUnknownAccount(string stripeObjectId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} subscription cancel_at_period_end is now {CancelAtPeriodEnd}")]
    private partial void LogCancelToggled(Guid accountId, bool cancelAtPeriodEnd);
}
