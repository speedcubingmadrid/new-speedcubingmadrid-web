using Ams.League.Infrastructure;
using Ams.Membership.Contracts;
using Ams.SharedKernel.Domain;
using Microsoft.EntityFrameworkCore;

namespace Ams.League.Application;

/// <summary>
/// Right to erasure in League (board decision 2026-12-31): only the scoring data is kept (participants, SOR AMS, results,
/// standings, manual adjustments) and the "no participa" mark, which keeps the person out of the public standings. The
/// Familiares requests (with the member's comment and the board's reason), the "vincula tu cuenta de la WCA" reminders and the
/// "¿Eres tú?" matches are deleted. Idempotent.
/// </summary>
internal sealed class LeagueErasureHandler(LeagueDbContext db) : IDomainEventHandler<AccountErased>
{
    public async Task HandleAsync(AccountErased domainEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(domainEvent);
        await db.FamilyRequests.Where(r => r.AccountId == domainEvent.AccountId).ExecuteDeleteAsync(cancellationToken);
        await db.WcaReminders.Where(r => r.AccountId == domainEvent.AccountId).ExecuteDeleteAsync(cancellationToken);
        await db.WcaMatches.Where(m => m.AccountId == domainEvent.AccountId).ExecuteDeleteAsync(cancellationToken);
    }
}
