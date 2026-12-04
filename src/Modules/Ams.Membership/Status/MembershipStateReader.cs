using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Ams.Membership.Status;

/// <summary>Everything read from the database about one account's membership, with the derived state.</summary>
internal sealed record MembershipSnapshot(
    MembershipState State,
    Member? Member,
    IReadOnlyList<MembershipPeriod> Periods,
    Subscription? Subscription)
{
    public bool IsMember => State.IsMember();
}

/// <summary>Builds <see cref="MembershipFacts"/> from the database and runs <see cref="MembershipStateCalculator"/>.</summary>
internal sealed class MembershipStateReader(MembershipDbContext db, TimeProvider time)
{
    /// <summary>Stripe Checkout sessions expire 24 h after creation.</summary>
    public static readonly TimeSpan CheckoutLifetime = TimeSpan.FromHours(24);

    public async Task<MembershipSnapshot> ReadAsync(Guid accountId, CancellationToken cancellationToken)
    {
        var member = await db.Members.AsNoTracking().FirstOrDefaultAsync(m => m.AccountId == accountId, cancellationToken);
        var periods = await db.Periods.AsNoTracking().Where(p => p.AccountId == accountId).ToListAsync(cancellationToken);
        var subscription = await db.Subscriptions.AsNoTracking()
            .Where(s => s.AccountId == accountId)
            .OrderByDescending(s => s.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

        var now = time.GetUtcNow();
        var facts = new MembershipFacts(
            [.. periods.Select(p => new PeriodSpan(p.StartsAt, p.EndsAt))],
            subscription is null ? null : new SubscriptionFacts(subscription.Status, subscription.CancelAtPeriodEnd),
            member is { CheckoutSessionId: not null, CheckoutStartedAt: { } started } ? started + CheckoutLifetime : null);
        return new MembershipSnapshot(MembershipStateCalculator.Calculate(facts, now), member, periods, subscription);
    }
}
