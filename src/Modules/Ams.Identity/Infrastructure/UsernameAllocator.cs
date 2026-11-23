using Ams.Identity.Domain;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Ams.Identity.Infrastructure;

/// <summary>
/// Creates accounts with a generated username. <see cref="UsernameGenerator"/> picks the first free name using a DB
/// check; the unique index stays the source of truth, so a lost race (SQLSTATE 23505 on the username index) is retried
/// with a fresh check, which then sees the winner and takes the next suffix.
/// </summary>
internal sealed class UsernameAllocator(IdentityDbContext db, TimeProvider time)
{
    internal const string UsernameIndex = "ix_accounts_username";
    private const int MaxAttempts = 10;

    /// <summary>Returns the first username that is free right now (no reservation).</summary>
    public Task<string> FindFreeUsernameAsync(string? firstName, string? lastName, CancellationToken cancellationToken = default) =>
        UsernameGenerator.GenerateAsync(
            firstName,
            lastName,
            (candidate, ct) => db.Accounts.AnyAsync(a => a.Username == candidate, ct),
            cancellationToken);

    /// <summary>Inserts a new account with a generated username, retrying on unique-violation races.</summary>
    public async Task<Account> CreateAccountAsync(
        string firstName,
        string lastName,
        DateOnly? birthDate = null,
        string? contactEmail = null,
        CancellationToken cancellationToken = default)
    {
        for (var attempt = 1; ; attempt++)
        {
            var account = new Account
            {
                Id = Guid.CreateVersion7(),
                Username = await FindFreeUsernameAsync(firstName, lastName, cancellationToken),
                FirstName = firstName,
                LastName = lastName,
                BirthDate = birthDate,
                ContactEmail = contactEmail,
                CreatedAt = time.GetUtcNow(),
            };
            db.Accounts.Add(account);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
                return account;
            }
            catch (DbUpdateException ex) when (IsUsernameCollision(ex) && attempt < MaxAttempts)
            {
                db.Entry(account).State = EntityState.Detached;
            }
        }
    }

    private static bool IsUsernameCollision(DbUpdateException ex) =>
        ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg
        && pg.ConstraintName == UsernameIndex;
}
