using Ams.Identity.Contracts;
using Ams.League.Infrastructure;
using Ams.SharedKernel.Results;
using Microsoft.EntityFrameworkCore;

namespace Ams.League.Application;

/// <summary>A member marked "no participa".</summary>
internal sealed record OptOutItem(Guid AccountId, string? WcaId, string Name, DateTimeOffset CreatedAt);

/// <summary>Outcome of marking someone: whether the running season lost a participant (the caller queues a rescore).</summary>
internal sealed record OptOutOutcome(Guid AccountId, Guid? RescoreSeasonId);

/// <summary>
/// "No participa" (reglamento 5: a member who does not want to take part tells the board). Marked by WCA ID; the person
/// leaves the running season at once (results and adjustments included) and is skipped by every start proposal until the
/// mark is removed.
/// </summary>
internal sealed class OptOutService(LeagueDbContext db, IIdentityApi identity, TimeProvider time)
{
    public async Task<IReadOnlyList<OptOutItem>> ListAsync(CancellationToken ct)
    {
        var rows = await db.OptOuts.AsNoTracking().OrderByDescending(o => o.CreatedAt).ToListAsync(ct);
        var people = await identity.GetPeopleAsync(rows.Select(r => r.AccountId).ToList(), ct);
        return rows
            .Select(r => people.TryGetValue(r.AccountId, out var p)
                ? new OptOutItem(r.AccountId, p.WcaId, $"{p.FirstName} {p.LastName}".Trim(), r.CreatedAt)
                : new OptOutItem(r.AccountId, null, "Cuenta eliminada", r.CreatedAt))
            .ToList();
    }

    public async Task<Result<OptOutOutcome>> AddAsync(string wcaId, Guid? by, CancellationToken ct)
    {
        var normalized = wcaId?.Trim().ToUpperInvariant() ?? string.Empty;
        var accountId = (await identity.GetWcaIdsAsync(ct)).Where(kv => kv.Value == normalized).Select(kv => (Guid?)kv.Key).FirstOrDefault();
        if (accountId is not { } id)
        {
            return Result.Failure<OptOutOutcome>(Error.NotFound("wca_id_not_linked", "No account has this WCA ID linked."));
        }

        if (!await db.OptOuts.AnyAsync(o => o.AccountId == id, ct))
        {
            db.OptOuts.Add(new OptOut { AccountId = id, CreatedBy = by, CreatedAt = time.GetUtcNow() });
        }

        var running = await db.Seasons.AsNoTracking()
            .Where(s => s.Status == SeasonStatus.Running || s.Status == SeasonStatus.Draft)
            .Select(s => new { s.Id, s.Status })
            .ToListAsync(ct);
        Guid? rescore = null;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await db.SaveChangesAsync(ct);
        foreach (var season in running)
        {
            var removed = await db.Participants.Where(p => p.SeasonId == season.Id && p.AccountId == id).ExecuteDeleteAsync(ct);
            await db.CompetitionResults.Where(r => r.SeasonId == season.Id && r.AccountId == id).ExecuteDeleteAsync(ct);
            await db.ManualAdjustments.Where(a => a.SeasonId == season.Id && a.AccountId == id).ExecuteDeleteAsync(ct);
            await db.Standings.Where(s => s.SeasonId == season.Id && s.AccountId == id).ExecuteDeleteAsync(ct);
            if (removed > 0 && season.Status == SeasonStatus.Running)
            {
                rescore = season.Id;
            }
        }

        await tx.CommitAsync(ct);
        return Result.Success(new OptOutOutcome(id, rescore));
    }

    public async Task<bool> RemoveAsync(Guid accountId, CancellationToken ct) =>
        await db.OptOuts.Where(o => o.AccountId == accountId).ExecuteDeleteAsync(ct) > 0;
}
