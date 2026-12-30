using Ams.Api.IntegrationTests.Infrastructure;
using Ams.Identity.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Ams.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public class IdentityDataTests(ApiFixture fixture)
{
    private const string StrongPassword = "correct horse battery staple";

    private AsyncServiceScope NewScope() => fixture.Factory.Services.CreateAsyncScope();

    private static string Unique() => Guid.NewGuid().ToString("N")[..12];

    private static async Task<Account> CreateAccount(IdentityDbContext db, string? username = null, string? wcaId = null, DateOnly? birth = null)
    {
        var account = new Account
        {
            Id = Guid.CreateVersion7(),
            Username = username ?? "t" + Unique(),
            FirstName = "Test",
            LastName = "User",
            WcaId = wcaId,
            BirthDate = birth,
            CreatedAt = DateTimeOffset.UtcNow,
        };
        db.Accounts.Add(account);
        await db.SaveChangesAsync();
        return account;
    }

    private async Task<string?> RawScalar(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (await command.ExecuteScalarAsync()) as string;
    }

    private static void AssertUniqueViolation(DbUpdateException ex, string? constraint = null)
    {
        var pg = Assert.IsType<PostgresException>(ex.InnerException);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, pg.SqlState);
        if (constraint is not null)
        {
            Assert.Equal(constraint, pg.ConstraintName);
        }
    }

    [Fact]
    public async Task Identity_schema_has_only_the_expected_tables()
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT table_name FROM information_schema.tables WHERE table_schema = 'identity' ORDER BY table_name", connection);
        var tables = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            tables.Add(reader.GetString(0));
        }

        Assert.Equal(
            ["__ef_migrations_history", "account_roles", "accounts", "credentials", "duplicate_dismissals", "email_tokens", "external_logins", "guardianships", "known_devices", "outbox_messages", "recovery_codes", "sessions", "wca_conflicts"],
            tables);
    }

    [Fact]
    public async Task Username_is_unique()
    {
        await using var scope = NewScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var username = "u" + Unique();
        await CreateAccount(db, username);

        await using var scope2 = NewScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => CreateAccount(db2, username));
        AssertUniqueViolation(ex, UsernameAllocator.UsernameIndex);
    }

    [Fact]
    public async Task Wca_id_is_unique_but_many_accounts_may_have_none()
    {
        await using var scope = NewScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await CreateAccount(db);
        await CreateAccount(db);
        var wcaId = "2024" + Unique()[..4].ToUpperInvariant() + "01";
        await CreateAccount(db, wcaId: wcaId);

        await using var scope2 = NewScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => CreateAccount(db2, wcaId: wcaId));
        AssertUniqueViolation(ex);
    }

    [Fact]
    public async Task Login_email_is_unique_and_stored_lower_case()
    {
        await using var scope = NewScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationCredential>>();
        var email = $"{Unique()}@example.test";
        var first = await CreateAccount(db);
        var second = await CreateAccount(db);

        var created = await users.CreateAsync(new ApplicationCredential { AccountId = first.Id, UserName = email, CreatedAt = DateTimeOffset.UtcNow }, StrongPassword);
        Assert.True(created.Succeeded, string.Join(",", created.Errors.Select(e => e.Code)));

        // The Identity validator rejects the duplicate (case-insensitively)...
        var duplicate = await users.CreateAsync(
            new ApplicationCredential { AccountId = second.Id, UserName = email.ToUpperInvariant(), CreatedAt = DateTimeOffset.UtcNow }, StrongPassword);
        Assert.False(duplicate.Succeeded);
        Assert.Contains(duplicate.Errors, e => e.Code == "DuplicateUserName");

        // ...and the DB enforces it too, for writes that bypass the manager.
        await using var scope2 = NewScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<IdentityDbContext>();
        db2.Credentials.Add(new ApplicationCredential
        {
            Id = Guid.CreateVersion7(),
            AccountId = second.Id,
            UserName = email,
            NormalizedUserName = "OTHER-" + email.ToUpperInvariant(),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        AssertUniqueViolation(await Assert.ThrowsAsync<DbUpdateException>(() => db2.SaveChangesAsync()));

        // Upper-case login e-mail is refused by the check constraint.
        await using var scope3 = NewScope();
        var db3 = scope3.ServiceProvider.GetRequiredService<IdentityDbContext>();
        db3.Credentials.Add(new ApplicationCredential
        {
            Id = Guid.CreateVersion7(),
            AccountId = second.Id,
            UserName = "UPPER" + email.ToUpperInvariant(),
            NormalizedUserName = "UPPER" + email.ToUpperInvariant(),
            CreatedAt = DateTimeOffset.UtcNow,
        });
        var check = await Assert.ThrowsAsync<DbUpdateException>(() => db3.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.CheckViolation, Assert.IsType<PostgresException>(check.InnerException).SqlState);
    }

    [Fact]
    public async Task One_credential_per_account()
    {
        await using var scope = NewScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationCredential>>();
        var account = await CreateAccount(db);
        Assert.True((await users.CreateAsync(
            new ApplicationCredential { AccountId = account.Id, UserName = $"{Unique()}@example.test", CreatedAt = DateTimeOffset.UtcNow }, StrongPassword)).Succeeded);

        await using var scope2 = NewScope();
        var users2 = scope2.ServiceProvider.GetRequiredService<UserManager<ApplicationCredential>>();
        var ex = await Assert.ThrowsAsync<DbUpdateException>(() => users2.CreateAsync(
            new ApplicationCredential { AccountId = account.Id, UserName = $"{Unique()}@example.test", CreatedAt = DateTimeOffset.UtcNow }, StrongPassword));
        AssertUniqueViolation(ex);
    }

    [Fact]
    public async Task Credential_round_trip_hashes_the_password_and_enforces_the_policy()
    {
        await using var scope = NewScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationCredential>>();
        var account = await CreateAccount(db);
        var email = $"{Unique()}@example.test";

        var weak = await users.CreateAsync(new ApplicationCredential { AccountId = account.Id, UserName = email, CreatedAt = DateTimeOffset.UtcNow }, "tooshort");
        Assert.Contains(weak.Errors, e => e.Code == "PasswordTooShort");

        var credential = new ApplicationCredential { AccountId = account.Id, UserName = email, CreatedAt = DateTimeOffset.UtcNow };
        Assert.True((await users.CreateAsync(credential, StrongPassword)).Succeeded);

        var found = await users.FindByNameAsync(email.ToUpperInvariant());
        Assert.NotNull(found);
        Assert.True(await users.CheckPasswordAsync(found, StrongPassword));
        Assert.False(await users.CheckPasswordAsync(found, "wrong password here"));
        Assert.DoesNotContain(StrongPassword, await RawScalar("SELECT password_hash FROM identity.credentials WHERE id = @id", ("id", credential.Id)) ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Birth_date_and_totp_secret_are_encrypted_at_rest()
    {
        await using var scope = NewScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationCredential>>();
        var account = await CreateAccount(db, birth: new DateOnly(2009, 3, 14));
        var credential = new ApplicationCredential
        {
            AccountId = account.Id,
            UserName = $"{Unique()}@example.test",
            TotpSecret = "JBSWY3DPEHPK3PXP",
            CreatedAt = DateTimeOffset.UtcNow,
        };
        Assert.True((await users.CreateAsync(credential, StrongPassword)).Succeeded);

        var rawBirth = await RawScalar("SELECT birth_date FROM identity.accounts WHERE id = @id", ("id", account.Id));
        Assert.NotNull(rawBirth);
        Assert.DoesNotContain("2009", rawBirth, StringComparison.Ordinal);
        Assert.DoesNotContain("03-14", rawBirth, StringComparison.Ordinal);

        var rawTotp = await RawScalar("SELECT totp_secret FROM identity.credentials WHERE id = @id", ("id", credential.Id));
        Assert.NotNull(rawTotp);
        Assert.DoesNotContain("JBSWY3DPEHPK3PXP", rawTotp, StringComparison.Ordinal);

        await using var scope2 = NewScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<IdentityDbContext>();
        Assert.Equal(new DateOnly(2009, 3, 14), (await db2.Accounts.AsNoTracking().SingleAsync(a => a.Id == account.Id)).BirthDate);
        Assert.Equal("JBSWY3DPEHPK3PXP", (await db2.Credentials.AsNoTracking().SingleAsync(c => c.Id == credential.Id)).TotpSecret);
    }

    [Fact]
    public async Task Null_birth_date_is_stored_as_null()
    {
        await using var scope = NewScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var account = await CreateAccount(db);

        Assert.Null(await RawScalar("SELECT birth_date FROM identity.accounts WHERE id = @id", ("id", account.Id)));
    }

    [Fact]
    public async Task Sequential_collisions_get_numeric_suffixes()
    {
        var last = "Colision" + Unique();
        var names = new List<string>();
        for (var i = 0; i < 3; i++)
        {
            await using var scope = NewScope();
            var allocator = scope.ServiceProvider.GetRequiredService<UsernameAllocator>();
            names.Add((await allocator.CreateAccountAsync("María", last)).Username);
        }

        var stem = "maria." + last.ToLowerInvariant();
        stem = stem.Length > 30 ? stem[..30] : stem;
        Assert.Equal(stem, names[0]);
        Assert.StartsWith(stem[..^2], names[1], StringComparison.Ordinal);
        Assert.EndsWith("2", names[1], StringComparison.Ordinal);
        Assert.EndsWith("3", names[2], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Concurrent_registrations_with_the_same_name_all_get_distinct_usernames()
    {
        var last = "Carrera" + Unique()[..4];
        const int count = 12;

        var created = await Task.WhenAll(Enumerable.Range(0, count).Select(async _ =>
        {
            await using var scope = NewScope();
            var allocator = scope.ServiceProvider.GetRequiredService<UsernameAllocator>();
            return (await allocator.CreateAccountAsync("Pablo", last)).Username;
        }));

        Assert.Equal(count, created.Distinct().Count());
        Assert.All(created, name => Assert.Matches("^[a-z0-9._]{3,30}$", name));
        Assert.All(created, name => Assert.StartsWith("pablo.carrera", name, StringComparison.Ordinal));
    }
}
