using System.Text.Json;
using Ams.Membership.Billing;
using Ams.Membership.Infrastructure;
using Ams.Membership.Status;
using Ams.SharedKernel.Auditing;
using Ams.Stripe;
using Microsoft.Extensions.Logging;

namespace Ams.Membership.SelfService;

/// <summary>Outcome of a self-service subscription change: the new date or a stable error.</summary>
internal sealed record SelfServiceResult(DateTimeOffset? Date, int Status = 200, string? Code = null, string? Title = null)
{
    public bool IsOk => Code is null;

    public static SelfServiceResult Ok(DateTimeOffset? date) => new(date);

    public static SelfServiceResult Fail(int status, string code, string title) => new(null, status, code, title);
}

/// <summary>
/// The member cancels (at period end) or reactivates their own Stripe subscription (menu round). Stripe is called first;
/// the answer is then fed to the same <see cref="StripeWebhookProcessor"/> the webhook uses, with an in-process event that
/// carries its own id: the local row is refreshed at once and the mail (<c>cancellation-scheduled</c> / <c>reactivated</c>) is
/// queued exactly once, because the real webhook that follows finds the row already changed and sends nothing.
/// Members paid by other means (no Stripe subscription) are told to write to the board.
/// </summary>
internal sealed partial class SubscriptionSelfService(
    MembershipStateReader reader,
    IStripeGateway stripe,
    StripeWebhookProcessor processor,
    IAuditLog audit,
    TimeProvider time,
    ILogger<SubscriptionSelfService> logger)
{
    /// <summary>A subscription Stripe may still charge (anything but cancelled or never completed).</summary>
    public static bool IsLive(Subscription? subscription) =>
        subscription is { Status: not ("canceled" or "incomplete_expired" or "incomplete") };

    public async Task<SelfServiceResult> CancelAsync(Guid accountId, CancellationToken ct)
    {
        var snapshot = await reader.ReadAsync(accountId, ct);
        var sub = snapshot.Subscription;
        if (!IsLive(sub))
        {
            return SelfServiceResult.Fail(409, "no_subscription", "No tienes una suscripción de pago automático que cancelar.");
        }

        if (sub!.CancelAtPeriodEnd)
        {
            return SelfServiceResult.Fail(409, "already_cancelling", "Tu baja ya está programada.");
        }

        StripeSubscription updated;
        try
        {
            updated = await stripe.CancelSubscriptionAsync(sub.StripeSubscriptionId, SubscriptionCancellation.AtPeriodEnd, ct);
        }
        catch (Exception ex) when (ex is StripeGatewayException or StripeNotConfiguredException)
        {
            LogStripeFailure(ex, accountId);
            return Unavailable();
        }

        await RefreshAsync(sub.StripeSubscriptionId, ct);
        var now = time.GetUtcNow();
        var endsAt = snapshot.Periods.Where(p => p.ClosedAt == null).OrderByDescending(p => p.EndsAt).Select(p => (DateTimeOffset?)p.EndsAt).FirstOrDefault()
            ?? updated.CurrentPeriodEnd
            ?? sub.CurrentPeriodEnd;
        await audit.RecordAsync("membership.self_cancel_scheduled", "member", accountId.ToString(), new { endsAt }, ct);
        LogChanged(accountId, true, now);
        return SelfServiceResult.Ok(endsAt);
    }

    public async Task<SelfServiceResult> ReactivateAsync(Guid accountId, CancellationToken ct)
    {
        var snapshot = await reader.ReadAsync(accountId, ct);
        var sub = snapshot.Subscription;
        var now = time.GetUtcNow();
        if (!IsLive(sub) || !sub!.CancelAtPeriodEnd || (sub.CurrentPeriodEnd is { } end && end <= now))
        {
            return SelfServiceResult.Fail(409, "not_cancelling", "Tu baja no está programada.");
        }

        StripeSubscription updated;
        try
        {
            updated = await stripe.ResumeSubscriptionAsync(sub.StripeSubscriptionId, ct);
        }
        catch (Exception ex) when (ex is StripeGatewayException or StripeNotConfiguredException)
        {
            LogStripeFailure(ex, accountId);
            return Unavailable();
        }

        await RefreshAsync(sub.StripeSubscriptionId, ct);
        var renewsAt = updated.CurrentPeriodEnd ?? sub.CurrentPeriodEnd;
        await audit.RecordAsync("membership.self_reactivated", "member", accountId.ToString(), new { renewsAt }, ct);
        LogChanged(accountId, false, now);
        return SelfServiceResult.Ok(renewsAt);
    }

    private static SelfServiceResult Unavailable() =>
        SelfServiceResult.Fail(502, "payment_provider_unavailable", "El proveedor de pagos no está disponible. Inténtalo de nuevo en unos minutos.");

    /// <summary>
    /// Hands an in-process <c>customer.subscription.updated</c> event to the webhook processor (it re-reads the subscription from
    /// Stripe). A failure here is not fatal: Stripe has already changed and its own webhook will reconcile the local row.
    /// </summary>
    private async Task RefreshAsync(string subscriptionId, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var id = $"evt_self_{Guid.NewGuid():N}";
        var payload = JsonSerializer.Serialize(new
        {
            id,
            @object = "event",
            created = now.ToUnixTimeSeconds(),
            livemode = false,
            type = "customer.subscription.updated",
            data = new { @object = new { id = subscriptionId, @object = "subscription" } },
        });
        var evt = new StripeWebhookEvent(
            id, "customer.subscription.updated", now, false, null, "subscription", subscriptionId, new Dictionary<string, string>(), payload);
        try
        {
            await processor.ProcessAsync(evt, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogRefreshFailed(ex, subscriptionId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stripe call failed during a self-service subscription change for account {AccountId}.")]
    private partial void LogStripeFailure(Exception exception, Guid accountId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not refresh the local subscription {SubscriptionId} after a self-service change; the Stripe webhook will.")]
    private partial void LogRefreshFailed(Exception exception, string subscriptionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Account {AccountId} self-service cancel_at_period_end = {Cancelling} at {At}")]
    private partial void LogChanged(Guid accountId, bool cancelling, DateTimeOffset at);
}
