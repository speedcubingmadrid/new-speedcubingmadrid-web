using System.Globalization;
using Ams.Identity.Contracts;
using Ams.Membership.Contracts;
using Ams.Membership.Domain;
using Ams.Membership.Infrastructure;
using Ams.SharedKernel.Domain;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.Membership.PublicList;

internal sealed record PublicMemberItem(string FirstName, string LastName, string? WcaId, DateOnly MemberSince, DateOnly MemberUntil);

internal sealed record PublicMembersResponse(int TotalActive, int Shown, IReadOnlyList<PublicMemberItem> Members);

/// <summary>
/// Cached source of <c>GET /api/members/public</c> (spec: active, 14 or older, <c>publish_data</c> granted; total counts every
/// active member). The expensive part (database + Identity names) is cached for <see cref="Ttl"/> and dropped by
/// <see cref="Invalidate"/> (membership events, consent changes, admin grants and terminations). The cached entries keep the
/// period instants, so a member whose period ends inside the TTL disappears from the response on time.
/// </summary>
internal sealed class PublicMembersCache(IServiceScopeFactory scopes, TimeProvider time) : IDisposable
{
    public static readonly TimeSpan Ttl = TimeSpan.FromHours(1);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private Snapshot? _snapshot;

    private sealed record Entry(string FirstName, string LastName, string? WcaId, bool Visible, DateTimeOffset Starts, DateTimeOffset Ends, DateTimeOffset ActiveUntil);

    private sealed record Snapshot(DateTimeOffset LoadedAt, IReadOnlyList<Entry> Entries);

    public void Invalidate() => Volatile.Write(ref _snapshot, null);

    public void Dispose() => _gate.Dispose();

    public async Task<PublicMembersResponse> GetAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var snapshot = Volatile.Read(ref _snapshot);
        if (snapshot is null || now - snapshot.LoadedAt >= Ttl)
        {
            await _gate.WaitAsync(ct);
            try
            {
                snapshot = Volatile.Read(ref _snapshot);
                if (snapshot is null || now - snapshot.LoadedAt >= Ttl)
                {
                    snapshot = new Snapshot(now, await LoadAsync(now, ct));
                    Volatile.Write(ref _snapshot, snapshot);
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        var active = snapshot.Entries.Where(e => e.Starts <= now && now < e.ActiveUntil).ToList();
        var shown = active
            .Where(e => e.Visible)
            .Select(e => new PublicMemberItem(e.FirstName, e.LastName, e.WcaId, MadridTime.DateOf(e.Starts), MadridTime.DateOf(e.Ends)))
            .ToList();
        var culture = CultureInfo.GetCultureInfo("es-ES").CompareInfo;
        shown.Sort((a, b) =>
        {
            var c = culture.Compare(a.LastName, b.LastName, CompareOptions.IgnoreCase);
            return c != 0 ? c : culture.Compare(a.FirstName, b.FirstName, CompareOptions.IgnoreCase);
        });
        return new PublicMembersResponse(active.Count, shown.Count, shown);
    }

    /// <summary>
    /// One entry per member that is active now or will be inside the TTL (so the entry's own start/end decide at read time).
    /// "Active" here is the same as in the rest of the module: inside a paid period, or past its end while Stripe may still
    /// charge the renewal (<see cref="SubscriptionFacts.KeepsMembership"/>).
    /// </summary>
    private async Task<IReadOnlyList<Entry>> LoadAsync(DateTimeOffset now, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<MembershipDbContext>();
        var identity = scope.ServiceProvider.GetRequiredService<IIdentityApi>();

        var horizon = now + Ttl;
        var kept = (await db.Subscriptions.AsNoTracking()
                .Select(s => new { s.AccountId, s.Status, s.CancelAtPeriodEnd, s.CreatedAt })
                .ToListAsync(ct))
            .GroupBy(s => s.AccountId)
            .Where(g => g.OrderByDescending(s => s.CreatedAt).Select(s => new SubscriptionFacts(s.Status, s.CancelAtPeriodEnd)).First().KeepsMembership)
            .Select(g => g.Key)
            .ToHashSet();
        var candidates = await db.Periods.AsNoTracking()
            .Where(p => p.StartsAt <= horizon && (p.EndsAt > now || kept.Contains(p.AccountId)))
            .Select(p => new { p.AccountId, p.StartsAt, p.EndsAt })
            .ToListAsync(ct);

        // Only the last period of an account can outlive its end.
        var lastEnds = candidates.GroupBy(p => p.AccountId).ToDictionary(g => g.Key, g => g.Max(p => p.EndsAt));
        var periods = candidates
            .Select(p => new
            {
                p.AccountId,
                p.StartsAt,
                p.EndsAt, // the paid end, the one shown
                ActiveUntil = p.EndsAt == lastEnds[p.AccountId] && kept.Contains(p.AccountId) ? DateTimeOffset.MaxValue : p.EndsAt,
            })
            .Where(p => p.ActiveUntil > now)
            .ToList();
        if (periods.Count == 0)
        {
            return [];
        }

        var ids = periods.Select(p => p.AccountId).Distinct().ToList();
        var publishers = (await db.Consents.AsNoTracking()
                .Where(c => c.Type == ConsentTypes.PublishData && ids.Contains(c.AccountId))
                .Select(c => new { c.AccountId, c.Granted, c.GivenAt })
                .ToListAsync(ct))
            .GroupBy(c => c.AccountId)
            .Where(g => g.OrderByDescending(c => c.GivenAt).First().Granted)
            .Select(g => g.Key)
            .ToHashSet();
        var people = await identity.GetPeopleAsync(ids, ct);

        var entries = new List<Entry>(periods.Count);
        foreach (var period in periods)
        {
            if (!people.TryGetValue(period.AccountId, out var person))
            {
                continue;
            }

            // Without a birth date the age rules cannot be applied: never published.
            var visible = publishers.Contains(period.AccountId) && person.Age is { IsUnder14: false };
            entries.Add(new Entry(person.FirstName, person.LastName, person.WcaId, visible, period.StartsAt, period.EndsAt, period.ActiveUntil));
        }

        return entries;
    }
}

/// <summary>Drops the cache when the membership changes (outbox events).</summary>
internal sealed class PublicMembersInvalidator(PublicMembersCache cache) :
    IDomainEventHandler<MembershipStarted>,
    IDomainEventHandler<MembershipRenewed>,
    IDomainEventHandler<MembershipEnded>
{
    public Task HandleAsync(MembershipStarted domainEvent, CancellationToken cancellationToken = default) => Done();

    public Task HandleAsync(MembershipRenewed domainEvent, CancellationToken cancellationToken = default) => Done();

    public Task HandleAsync(MembershipEnded domainEvent, CancellationToken cancellationToken = default) => Done();

    private Task Done()
    {
        cache.Invalidate();
        return Task.CompletedTask;
    }
}

/// <summary><c>GET /api/members/public</c>: anonymous, cached 1 h server side, <c>Cache-Control: public, max-age=300</c> for the SSR and browsers.</summary>
internal static class PublicMembersEndpoint
{
    public static IServiceCollection AddPublicMembers(IServiceCollection services)
    {
        services.AddSingleton<PublicMembersCache>();
        services.AddScoped<IDomainEventHandler<MembershipStarted>, PublicMembersInvalidator>();
        services.AddScoped<IDomainEventHandler<MembershipRenewed>, PublicMembersInvalidator>();
        services.AddScoped<IDomainEventHandler<MembershipEnded>, PublicMembersInvalidator>();
        return services;
    }

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/members/public", async (PublicMembersCache cache, HttpContext http, CancellationToken ct) =>
        {
            http.Response.Headers.CacheControl = "public, max-age=300";
            return TypedResults.Ok(await cache.GetAsync(ct));
        }).AllowAnonymous();
        return endpoints;
    }
}
