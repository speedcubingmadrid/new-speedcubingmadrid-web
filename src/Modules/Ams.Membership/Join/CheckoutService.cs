using Ams.Identity.Contracts;
using Ams.Membership.Contracts;
using Ams.Membership.Infrastructure;
using Ams.Membership.Status;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Configuration;
using Ams.Stripe;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ams.Membership.Join;

internal enum CheckoutOutcome
{
    Ok,
    AlreadyMember,
    ProfileIncomplete,
    ProviderUnavailable,
}

internal sealed record CheckoutResult(CheckoutOutcome Outcome, string? CheckoutUrl = null, string? SessionId = null);

/// <summary>
/// Opens (or resumes) the Stripe Checkout of an account whose profile is complete. The Stripe customer is created once and
/// reused; an open stored session is reused while it has more than <see cref="MinRemaining"/> left.
/// </summary>
internal sealed partial class CheckoutService(
    MembershipDbContext db,
    MembershipStateReader reader,
    IMembershipApi membership,
    IIdentityApi identity,
    IStripeGateway stripe,
    IOptions<AppOptions> app,
    IAuditLog audit,
    TimeProvider time,
    ILogger<CheckoutService> logger)
{
    public static readonly TimeSpan MinRemaining = TimeSpan.FromMinutes(10);

    public async Task<CheckoutResult> StartAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var snapshot = await reader.ReadAsync(accountId, cancellationToken);
        var trialEnd = ManualRenewalTrialEnd(snapshot, time.GetUtcNow());
        if (snapshot.IsMember && trialEnd is null)
        {
            return new CheckoutResult(CheckoutOutcome.AlreadyMember);
        }

        var profile = await membership.GetProfileAsync(accountId, cancellationToken);
        var contact = await identity.GetContactAsync(accountId, cancellationToken);
        if (profile is not { ProfileComplete: true } || contact is null || (profile.IsMinor && profile.Guardian is null))
        {
            return new CheckoutResult(CheckoutOutcome.ProfileIncomplete);
        }

        // The payer is the guardian when the member is a minor (the card holder authorises the membership).
        var email = profile.IsMinor ? profile.Guardian!.Email : contact.Email;
        var name = profile.IsMinor ? profile.Guardian!.FullName : $"{contact.FirstName} {contact.LastName}".Trim();
        if (string.IsNullOrWhiteSpace(email))
        {
            return new CheckoutResult(CheckoutOutcome.ProfileIncomplete);
        }

        var member = await db.Members.FirstOrDefaultAsync(m => m.AccountId == accountId, cancellationToken);
        if (member is null)
        {
            var created = time.GetUtcNow();
            member = new Member { AccountId = accountId, CreatedAt = created, UpdatedAt = created };
            db.Members.Add(member);
        }

        var idText = accountId.ToString();
        try
        {
            var reusable = await FindReusableSessionAsync(member, idText, cancellationToken);
            if (reusable is not null)
            {
                return new CheckoutResult(CheckoutOutcome.Ok, reusable.Url, reusable.Id);
            }

            if (member.StripeCustomerId is null)
            {
                member.CustomerInGuardianName = profile.IsMinor;
                member.StripeCustomerId = await stripe.CreateCustomerAsync(
                    new CreateCustomerRequest(email, name, new Dictionary<string, string> { ["account_id"] = idText }),
                    cancellationToken);
                member.UpdatedAt = time.GetUtcNow();
                await db.SaveChangesAsync(cancellationToken); // keep the customer even if the session fails: the next attempt reuses it
            }

            var baseUrl = app.Value.PublicBaseUrl.TrimEnd('/');
            var session = await stripe.CreateSubscriptionCheckoutAsync(
                new CreateCheckoutSessionRequest(
                    member.StripeCustomerId,
                    null,
                    idText,
                    new Dictionary<string, string> { ["kind"] = "membership", ["account_id"] = idText },
                    baseUrl + "/hazte-socio/gracias?session_id={CHECKOUT_SESSION_ID}",
                    baseUrl + "/hazte-socio?step=pago",
                    trialEnd),
                cancellationToken);
            if (string.IsNullOrEmpty(session.Url))
            {
                throw new StripeGatewayException("Checkout session without URL.");
            }

            var now = time.GetUtcNow();
            member.CheckoutSessionId = session.Id;
            member.CheckoutStartedAt = now;
            member.CheckoutReminder24hSentAt = null;
            member.CheckoutReminder7dSentAt = null;
            member.UpdatedAt = now;
            await db.SaveChangesAsync(cancellationToken);
            await audit.RecordAsync("membership.checkout_started", "member", idText, cancellationToken: cancellationToken);
            return new CheckoutResult(CheckoutOutcome.Ok, session.Url, session.Id);
        }
        catch (Exception ex) when (ex is StripeGatewayException or StripeNotConfiguredException)
        {
            LogProviderFailure(ex, accountId);
            return new CheckoutResult(CheckoutOutcome.ProviderUnavailable);
        }
    }

    /// <summary>Stripe Checkout needs a trial end at least 48 hours ahead.</summary>
    public static readonly TimeSpan MinTrial = TimeSpan.FromHours(48) + TimeSpan.FromMinutes(5);

    /// <summary>
    /// Invitation to renew a manual membership (spec, alta manual): a member inside a paid period with no live Stripe
    /// subscription (cash, transfer, Bizum) may open a Checkout whose first charge is when the paid time ends
    /// (<c>trial_end</c>), so the periods never overlap. Null for everyone else (they are simply "already a member").
    /// Within the last 48 hours Stripe cannot start a trial earlier than that, so the charge then happens at the earliest
    /// allowed instant (a gap of up to 48 h is ignored by the continuity rule).
    /// </summary>
    internal static DateTimeOffset? ManualRenewalTrialEnd(MembershipSnapshot snapshot, DateTimeOffset now)
    {
        if (snapshot.State != Domain.MembershipState.Member || snapshot.Subscription is { Status: not ("canceled" or "incomplete_expired" or "incomplete") } || snapshot.Periods.Count == 0
            || snapshot.Periods.OrderByDescending(p => p.EndsAt).First().Cause is not (BillingValues.CauseManual or BillingValues.CauseMigrated))
        {
            return null;
        }

        var end = Domain.PeriodCalculator.InvitationTrialEnd(
            new Domain.PeriodSpan(snapshot.Periods.Min(p => p.StartsAt), snapshot.Periods.Max(p => p.EndsAt)));
        return end > now + MinTrial ? end : now + MinTrial;
    }

    private async Task<StripeCheckoutSession?> FindReusableSessionAsync(Member member, string accountId, CancellationToken cancellationToken)
    {
        if (member.CheckoutSessionId is not { } id)
        {
            return null;
        }

        var session = await stripe.GetCheckoutSessionAsync(id, cancellationToken);
        return session is { Status: "open", Url.Length: > 0 }
            && session.ClientReferenceId == accountId
            && session.ExpiresAt - time.GetUtcNow() > MinRemaining
                ? session
                : null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Stripe unavailable while opening the checkout of account {AccountId}.")]
    private partial void LogProviderFailure(Exception exception, Guid accountId);
}
