using Ams.Identity.Contracts;
using Ams.Membership.Contracts;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.Membership.Notifications;
using Ams.Membership.PublicList;
using Ams.Membership.Status;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Outbox;
using Ams.Stripe;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.Membership.Admin;

/// <summary>
/// Board actions on a member: manual membership (cash, transfer, Bizum), manual termination, historical "member since" and
/// resending the welcome mail. Every mutation is audited with the acting admin's e-mail (non-sensitive context only).
/// </summary>
internal sealed partial class MemberCommands(
    MembershipDbContext db,
    MembershipStateReader reader,
    MembershipMailer mailer,
    IIdentityApi identity,
    IStripeGateway stripe,
    IAuditLog audit,
    PublicMembersCache publicCache,
    TimeProvider time,
    ILogger<MemberCommands> logger)
{
    public static readonly string[] ManualMethods = ["cash", "transfer", "bizum"];

    public const decimal MaxManualAmount = 1000m;

    /// <summary>A manual period may be renewed early (starting when the current one ends) only inside this window, like the renewal notice.</summary>
    public static readonly TimeSpan EarlyRenewalWindow = TimeSpan.FromDays(30);

    public const int ReasonMin = 3;
    public const int ReasonMax = 500;

    // ---- historical since ----

    public async Task<AdminResult<HistoricalSinceResponse>> SetHistoricalSinceAsync(Guid accountId, HistoricalSinceBody body, AdminActor actor, CancellationToken ct)
    {
        var reason = body.Reason?.Trim();
        if (body.Date is not { } date)
        {
            return AdminResult<HistoricalSinceResponse>.Fail(400, "date_required", "Indica la fecha.");
        }

        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax)
        {
            return AdminResult<HistoricalSinceResponse>.Fail(400, "reason_required", "Indica el motivo (entre 3 y 500 caracteres).");
        }

        var today = MadridTime.DateOf(time.GetUtcNow());
        if (date < new DateOnly(2000, 1, 1) || date > today)
        {
            return AdminResult<HistoricalSinceResponse>.Fail(400, "date_out_of_range", "La fecha debe estar entre 2000 y hoy.");
        }

        if (!long.TryParse(body.Version, out var version) || version < 0)
        {
            return AdminResult<HistoricalSinceResponse>.Fail(400, "version_required", "Falta la versión de la ficha.");
        }

        if (await identity.GetContactAsync(accountId, ct) is null)
        {
            return NotFound<HistoricalSinceResponse>();
        }

        var now = time.GetUtcNow();
        now = new DateTimeOffset(now.Ticks - (now.Ticks % 10), TimeSpan.Zero); // PostgreSQL keeps microseconds: the version must round-trip
        var before = await db.Members.AsNoTracking().Where(m => m.AccountId == accountId).Select(m => m.HistoricalSince).FirstOrDefaultAsync(ct);
        if (version == 0)
        {
            // The member row does not exist yet: create it; a concurrent creation hits the primary key.
            db.Members.Add(new Member { AccountId = accountId, HistoricalSince = date, HistoricalSinceReason = reason, CreatedAt = now, UpdatedAt = now });
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch (DbUpdateException)
            {
                db.ChangeTracker.Clear();
                return Conflict<HistoricalSinceResponse>();
            }
        }
        else
        {
            var expected = new DateTimeOffset(version, TimeSpan.Zero);
            var rows = await db.Members
                .Where(m => m.AccountId == accountId && m.UpdatedAt == expected)
                .ExecuteUpdateAsync(
                    s => s.SetProperty(m => m.HistoricalSince, date).SetProperty(m => m.HistoricalSinceReason, reason).SetProperty(m => m.UpdatedAt, now),
                    ct);
            if (rows == 0)
            {
                return Conflict<HistoricalSinceResponse>();
            }
        }

        await audit.RecordAsync(
            "member.historical_since_changed",
            "member",
            accountId.ToString(),
            new { from = before, to = date, reason },
            ct);
        return AdminResult<HistoricalSinceResponse>.Ok(new HistoricalSinceResponse(date, now.UtcTicks.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }

    // ---- manual membership ----

    public async Task<AdminResult<ManualMembershipResponse>> GrantManualAsync(Guid accountId, ManualMembershipBody body, AdminActor actor, CancellationToken ct)
    {
        var method = body.Method?.Trim().ToLowerInvariant();
        var now = time.GetUtcNow();
        var today = MadridTime.DateOf(now);
        if (body.PaidOn is not { } paidOn || paidOn > today.AddDays(31) || paidOn < today.AddYears(-2))
        {
            return AdminResult<ManualMembershipResponse>.Fail(400, "date_out_of_range", "La fecha de pago no es válida.");
        }

        if (body.Amount is not { } amount || amount < 0m || amount > MaxManualAmount || decimal.Round(amount, 2) != amount)
        {
            return AdminResult<ManualMembershipResponse>.Fail(400, "amount_invalid", "El importe no es válido (entre 0 y 1000 euros, dos decimales).");
        }

        if (method is null || !ManualMethods.Contains(method))
        {
            return AdminResult<ManualMembershipResponse>.Fail(400, "method_invalid", "El método debe ser efectivo, transferencia o Bizum.");
        }

        var note = body.Note?.Trim();
        if (note is { Length: > 200 })
        {
            return AdminResult<ManualMembershipResponse>.Fail(400, "note_too_long", "La nota admite hasta 200 caracteres.");
        }

        if (await identity.GetContactAsync(accountId, ct) is null)
        {
            return NotFound<ManualMembershipResponse>();
        }

        // Board decision 2026-12-12: every adult member has a NIF (minors: their guardian's, asked with the guardian data).
        var age = await identity.GetAgeAsync(accountId, ct);
        if (age is not null && ConsentPolicy.NifRequired(age)
            && !await db.Members.AsNoTracking().AnyAsync(m => m.AccountId == accountId && m.Nif != null, ct))
        {
            return AdminResult<ManualMembershipResponse>.Fail(409, "nif_required", "La persona es mayor de edad y no tiene NIF: debe añadirlo en «Mi cuenta» antes del alta.");
        }

        var snapshot = await reader.ReadAsync(accountId, ct);
        if (snapshot.Subscription is { } existing && IsLive(existing) && !existing.CancelAtPeriodEnd)
        {
            return AdminResult<ManualMembershipResponse>.Fail(409, "subscription_active", "Tiene una suscripción activa en Stripe: cancélala antes de registrar un pago manual.");
        }

        var spans = snapshot.Periods.Select(p => new PeriodSpan(p.StartsAt, p.EndsAt)).ToList();
        var requested = MadridTime.StartOfDay(paidOn);
        var covering = spans.Where(s => s.Contains(requested)).OrderByDescending(s => s.EndsAt).FirstOrDefault();
        if (covering is not null && covering.EndsAt - requested > EarlyRenewalWindow)
        {
            return AdminResult<ManualMembershipResponse>.Fail(409, "already_member", "Ya es socio en esa fecha.");
        }

        var plan = PeriodCalculator.RenewalStart(spans, requested);
        var span = new PeriodSpan(plan, PeriodCalculator.EndOfPeriod(plan));
        var renewal = spans.Any(p => p.EndsAt <= span.StartsAt && span.StartsAt - p.EndsAt <= MembershipContinuity.MaxIgnoredGap);

        var member = snapshot.Member is null
            ? null
            : await db.Members.FirstAsync(m => m.AccountId == accountId, ct);
        if (member is null)
        {
            member = new Member { AccountId = accountId, CreatedAt = now, UpdatedAt = now };
            db.Members.Add(member);
        }

        member.Level ??= "socio";
        member.Source ??= BillingValues.SourceManual;
        member.UpdatedAt = now;

        var payment = new Payment
        {
            Id = Guid.CreateVersion7(),
            AccountId = accountId,
            Kind = BillingValues.KindMembership,
            Source = BillingValues.SourceManual,
            Method = method,
            AmountGross = amount,
            AmountNet = amount,
            PaidAt = requested,
            Status = BillingValues.PaymentPaid,
            RecordedByAccountId = actor.AccountId,
            CreatedAt = now,
            UpdatedAt = now,
        };
        var period = new MembershipPeriod
        {
            Id = Guid.CreateVersion7(),
            AccountId = accountId,
            StartsAt = span.StartsAt,
            EndsAt = span.EndsAt,
            Cause = BillingValues.CauseManual,
            PaymentId = payment.Id,
            CreatedAt = now,
        };
        db.Payments.Add(payment);
        db.Periods.Add(period);
        db.Set<OutboxMessage>().Add(renewal
            ? OutboxMessage.From(new MembershipRenewed(now, accountId, span.StartsAt, span.EndsAt))
            : OutboxMessage.From(new MembershipStarted(now, accountId, span.StartsAt, span.EndsAt)));
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            return AdminResult<ManualMembershipResponse>.Fail(409, "already_member", "Ya es socio en esa fecha.");
        }

        await audit.RecordAsync(
            "membership.manual_granted",
            "member",
            accountId.ToString(),
            new { paymentId = payment.Id, periodId = period.Id, paidOn, amount, method, note, startsAt = span.StartsAt, endsAt = span.EndsAt, renewal },
            ct);
        publicCache.Invalidate();

        var welcome = false;
        if (body.SendWelcome)
        {
            welcome = await mailer.WelcomeAsync(accountId, "manual-" + payment.Id.ToString("N"), payment, span.StartsAt, span.EndsAt, ct);
        }

        return AdminResult<ManualMembershipResponse>.Ok(new ManualMembershipResponse(period.Id, payment.Id, span.StartsAt, span.EndsAt, renewal, welcome));
    }

    // ---- termination ----

    public async Task<AdminResult<TerminateResponse>> TerminateAsync(Guid accountId, TerminateBody body, AdminActor actor, CancellationToken ct)
    {
        var reason = body.Reason?.Trim();
        var effective = body.Effective?.Trim().ToLowerInvariant();
        var stripeAction = (body.StripeAction?.Trim().ToLowerInvariant()) is { Length: > 0 } s ? s : "cancel";
        if (effective is not ("period_end" or "immediate"))
        {
            return AdminResult<TerminateResponse>.Fail(400, "effective_invalid", "La baja debe ser al final del periodo o inmediata.");
        }

        if (reason is null || reason.Length < ReasonMin || reason.Length > ReasonMax)
        {
            return AdminResult<TerminateResponse>.Fail(400, "reason_required", "Indica el motivo (entre 3 y 500 caracteres).");
        }

        if (stripeAction is not ("cancel" or "none" or "keep"))
        {
            return AdminResult<TerminateResponse>.Fail(400, "stripe_action_invalid", "La acción sobre Stripe debe ser cancel o none.");
        }

        var snapshot = await reader.ReadAsync(accountId, ct);
        if (!snapshot.IsMember)
        {
            return AdminResult<TerminateResponse>.Fail(409, "not_member", "No es socio actualmente.");
        }

        var now = time.GetUtcNow();
        var immediate = effective == "immediate";
        var current = snapshot.Periods.Where(p => p.StartsAt <= now && now < p.EndsAt).OrderByDescending(p => p.EndsAt).FirstOrDefault()
            ?? snapshot.Periods.OrderByDescending(p => p.EndsAt).First();

        // 1. Stripe first: when it fails nothing changed locally and the board can retry.
        var stripeCancelled = false;
        var sub = snapshot.Subscription;
        if (stripeAction == "cancel" && sub is not null && IsLive(sub))
        {
            try
            {
                await stripe.CancelSubscriptionAsync(
                    sub.StripeSubscriptionId,
                    immediate ? SubscriptionCancellation.Immediately : SubscriptionCancellation.AtPeriodEnd,
                    ct);
                stripeCancelled = true;
            }
            catch (Exception ex) when (ex is StripeGatewayException or StripeNotConfiguredException)
            {
                LogStripeFailure(ex, accountId);
                return AdminResult<TerminateResponse>.Fail(502, "provider_unavailable", "No hemos podido hablar con Stripe. Inténtalo de nuevo en unos minutos.");
            }
        }

        // 2. Local state.
        var periods = await db.Periods.Where(p => p.AccountId == accountId && p.ClosedAt == null).ToListAsync(ct);
        var localSub = stripeCancelled ? await db.Subscriptions.FirstOrDefaultAsync(s => s.Id == sub!.Id, ct) : null;
        DateTimeOffset endsAt;
        if (immediate)
        {
            endsAt = now;
            foreach (var period in periods.Where(p => p.StartsAt < now))
            {
                if (period.EndsAt > now)
                {
                    period.EndsAt = now > period.StartsAt ? now : period.StartsAt.AddSeconds(1);
                }

                period.ClosedAt = now;
                period.EndCause = BillingValues.EndTerminated;
                period.EndReason = reason;
            }

            db.Set<OutboxMessage>().Add(OutboxMessage.From(new MembershipEnded(now, accountId, now, BillingValues.EndTerminated)));
            if (localSub is not null)
            {
                localSub.Status = "canceled";
                localSub.EndedAt = now;
                localSub.UpdatedAt = now;
            }
        }
        else
        {
            endsAt = current.EndsAt;
            // The reason marks the planned termination: the expiry job then closes the period as "terminated" and no renewal notice goes out.
            current = periods.FirstOrDefault(p => p.Id == current.Id) ?? current;
            current.EndReason = reason;
            current.RenewalReminderSentAt ??= now;
            if (localSub is not null)
            {
                localSub.CancelAtPeriodEnd = true;
                localSub.UpdatedAt = now;
            }
        }

        await db.SaveChangesAsync(ct);
        await audit.RecordAsync(
            "membership.terminated",
            "member",
            accountId.ToString(),
            new { effective, stripeAction, stripeCancelled, reason, endsAt },
            ct);
        publicCache.Invalidate();

        if (body.SendEmail)
        {
            _ = immediate
                ? await mailer.EndedAsync(accountId, current.Id, now, ct)
                : await mailer.CancellationScheduledAsync(accountId, "terminate:" + current.Id.ToString("N"), endsAt, ct);
        }

        return AdminResult<TerminateResponse>.Ok(new TerminateResponse(effective, stripeCancelled, endsAt));
    }

    // ---- resend welcome ----

    public async Task<AdminResult<ResendWelcomeResponse>> ResendWelcomeAsync(Guid accountId, AdminActor actor, CancellationToken ct)
    {
        var period = await db.Periods.AsNoTracking().Where(p => p.AccountId == accountId).OrderByDescending(p => p.StartsAt).FirstOrDefaultAsync(ct);
        if (period is null)
        {
            return AdminResult<ResendWelcomeResponse>.Fail(409, "not_member", "Nunca ha sido socio.");
        }

        var payment = await db.Payments.AsNoTracking()
            .Where(p => p.AccountId == accountId && p.Kind == BillingValues.KindMembership && p.Status != BillingValues.PaymentFailed)
            .OrderByDescending(p => p.PaidAt)
            .FirstOrDefaultAsync(ct);
        if (payment is null)
        {
            return AdminResult<ResendWelcomeResponse>.Fail(409, "no_payment", "No hay ningún pago de cuota registrado.");
        }

        // One resend per hour per account: a double click does not send twice.
        var hour = time.GetUtcNow().ToString("yyyyMMddHH", System.Globalization.CultureInfo.InvariantCulture);
        var queued = await mailer.WelcomeAsync(accountId, $"resend-{accountId:N}-{hour}", payment, period.StartsAt, period.EndsAt, ct);
        await audit.RecordAsync("membership.welcome_resent", "member", accountId.ToString(), new { queued }, ct);
        return AdminResult<ResendWelcomeResponse>.Ok(new ResendWelcomeResponse(queued));
    }

    /// <summary>A subscription Stripe may still charge (anything but cancelled or never completed).</summary>
    private static bool IsLive(Subscription subscription) => subscription.Status is not ("canceled" or "incomplete_expired" or "incomplete");

    private static AdminResult<T> NotFound<T>() => AdminResult<T>.Fail(404, "not_found", "No encontrado.");

    private static AdminResult<T> Conflict<T>() =>
        AdminResult<T>.Fail(409, "concurrency_conflict", "La ficha ha cambiado mientras la editabas. Recárgala y vuelve a intentarlo.");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stripe call failed while terminating the membership of account {AccountId}.")]
    private partial void LogStripeFailure(Exception exception, Guid accountId);
}
