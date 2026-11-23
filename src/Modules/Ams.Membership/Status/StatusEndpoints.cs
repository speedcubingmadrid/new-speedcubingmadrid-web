using System.Globalization;
using Ams.Membership.Billing;
using Ams.Membership.Contracts;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.Membership.Join;
using Ams.SharedKernel.Auditing;
using Ams.Stripe;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.Membership.Status;

internal sealed record PeriodResponse(DateTimeOffset StartsAt, DateTimeOffset EndsAt);

internal sealed record PaymentResponse(DateTimeOffset PaidAt, decimal Amount, string Currency, string Status, decimal RefundedAmount, string? ReceiptUrl);

internal sealed record MyMembershipResponse(
    string State,
    bool IsMember,
    DateOnly? HistoricalSince,
    PeriodResponse? CurrentPeriod,
    bool RenewsAutomatically,
    bool CanResumePayment,
    bool CanManagePayment,
    bool PaymentInGuardianName,
    bool CancelAtPeriodEnd,
    bool HasSubscription,
    IReadOnlyList<PaymentResponse> Payments);

internal sealed record SessionStatusResponse(string Status);

internal sealed record PortalResponse(string Url);

/// <summary>
/// <c>GET /api/me/membership</c>, <c>GET /api/membership/session-status</c> and <c>POST /api/membership/portal</c> (M3.4).
/// Signed-in only (cookie; the CSRF header on POST is enforced by the Identity pipeline). Never cached.
/// </summary>
internal static partial class StatusEndpoints
{
    private const int MaxPayments = 20;

    public static IEndpointRouteBuilder MapStatus(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/me/membership", GetMine).RequireAuthorization().AddEndpointFilter(JoinEndpoints.NoStoreFilter);
        var group = endpoints.MapGroup("/api/membership").RequireAuthorization().AddEndpointFilter(JoinEndpoints.NoStoreFilter);
        group.MapGet("/session-status", GetSessionStatus);
        group.MapPost("/portal", OpenPortal);
        return endpoints;
    }

    /// <summary>Wire name of a state: snake_case of the enum name.</summary>
    internal static string StateName(MembershipState state) => state switch
    {
        MembershipState.Registered => "registered",
        MembershipState.PaymentStarted => "payment_started",
        MembershipState.Member => "member",
        MembershipState.ScheduledCancellation => "scheduled_cancellation",
        MembershipState.PaymentPending => "payment_pending",
        _ => "expired",
    };

    private static Guid? Subject(ICurrentUser user) => user.AccountId is { } real ? user.ActingAsId ?? real : null;

    private static async Task<IResult> GetMine(
        ICurrentUser user,
        MembershipStateReader reader,
        IMembershipApi membership,
        GuardianPayerCheck payerCheck,
        MembershipDbContext db,
        TimeProvider time,
        CancellationToken ct)
    {
        if (Subject(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var now = time.GetUtcNow();
        var snapshot = await reader.ReadAsync(accountId, ct);
        var profile = await membership.GetProfileAsync(accountId, ct);

        var current = snapshot.Periods.Where(p => p.StartsAt <= now && now < p.EndsAt).OrderByDescending(p => p.EndsAt).FirstOrDefault();
        var historical = snapshot.Member?.HistoricalSince
            ?? (snapshot.Periods.Count == 0
                ? null
                : MadridTime.DateOf(snapshot.Periods.Min(p => p.StartsAt)));
        var renews = snapshot.IsMember
            && snapshot.Subscription is { Status: "active" or "trialing", CancelAtPeriodEnd: false };

        var payments = (await db.Payments.AsNoTracking()
                .Where(p => p.AccountId == accountId && p.Kind == BillingValues.KindMembership && p.Status != BillingValues.PaymentFailed)
                .OrderByDescending(p => p.PaidAt)
                .Take(MaxPayments)
                .ToListAsync(ct))
            .Select(p => new PaymentResponse(p.PaidAt, p.AmountGross, p.Currency, p.Status, p.RefundedAmount, p.ReceiptUrl))
            .ToArray();

        return TypedResults.Ok(new MyMembershipResponse(
            StateName(snapshot.State),
            snapshot.IsMember,
            historical,
            current is null ? null : new PeriodResponse(current.StartsAt, current.EndsAt),
            renews,
            !snapshot.IsMember && profile is { ProfileComplete: true },
            snapshot.Member?.StripeCustomerId is not null,
            await IsPaymentInGuardianNameAsync(snapshot.Member, profile, payerCheck, ct),
            SelfService.SubscriptionSelfService.IsLive(snapshot.Subscription) && snapshot.Subscription!.CancelAtPeriodEnd,
            SelfService.SubscriptionSelfService.IsLive(snapshot.Subscription),
            payments));
    }

    /// <summary>An adult whose Stripe customer still carries the guardian's e-mail (checked against Stripe only for the few flagged members).</summary>
    private static async Task<bool> IsPaymentInGuardianNameAsync(Member? member, MemberProfile? profile, GuardianPayerCheck payerCheck, CancellationToken ct) =>
        member is { CustomerInGuardianName: true } && profile is { IsMinor: false, BirthDate: not null }
            && await payerCheck.StillInGuardianNameAsync(member, ct);

    private static async Task<IResult> GetSessionStatus(
        string? session_id,
        ICurrentUser user,
        MembershipStateReader reader,
        IStripeGateway stripe,
        ILogger<MembershipStateReader> logger,
        CancellationToken ct)
    {
        if (Subject(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        // Cheap path: once the webhook opened the period nothing else is needed (the answer is about the caller's own state).
        if ((await reader.ReadAsync(accountId, ct)).IsMember)
        {
            return TypedResults.Ok(new SessionStatusResponse("member"));
        }

        if (string.IsNullOrEmpty(session_id) || session_id.Length > 200 || !session_id.StartsWith("cs_", StringComparison.Ordinal))
        {
            return NotFound();
        }

        StripeCheckoutSession? session;
        try
        {
            session = await stripe.GetCheckoutSessionAsync(session_id, ct);
        }
        catch (Exception ex) when (ex is StripeGatewayException or StripeNotConfiguredException)
        {
            LogStripeFailure(logger, ex, accountId);
            return JoinEndpoints.ProviderUnavailable();
        }

        if (session is null || session.ClientReferenceId != accountId.ToString())
        {
            return NotFound();
        }

        return TypedResults.Ok(new SessionStatusResponse(session.Status switch
        {
            "complete" => "processing",
            "expired" => "expired",
            _ => "open",
        }));
    }

    private static async Task<IResult> OpenPortal(
        ICurrentUser user,
        MembershipDbContext db,
        IStripeGateway stripe,
        ILogger<MembershipStateReader> logger,
        CancellationToken ct)
    {
        if (Subject(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        var customerId = await db.Members.AsNoTracking()
            .Where(m => m.AccountId == accountId)
            .Select(m => m.StripeCustomerId)
            .FirstOrDefaultAsync(ct);
        if (customerId is null)
        {
            return JoinEndpoints.Problem(409, "no_customer", "Todavía no tienes ningún pago que gestionar.");
        }

        try
        {
            var portal = await stripe.CreatePortalSessionAsync(customerId, ct);
            return TypedResults.Ok(new PortalResponse(portal.Url));
        }
        catch (Exception ex) when (ex is StripeGatewayException or StripeNotConfiguredException)
        {
            LogStripeFailure(logger, ex, accountId);
            return JoinEndpoints.ProviderUnavailable();
        }
    }

    private static IResult NotFound() => JoinEndpoints.Problem(404, "not_found", "No encontrado.");

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stripe call failed for account {AccountId}.")]
    private static partial void LogStripeFailure(ILogger logger, Exception exception, Guid accountId);
}
