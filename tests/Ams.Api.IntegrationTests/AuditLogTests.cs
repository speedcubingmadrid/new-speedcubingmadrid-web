using Ams.Api.IntegrationTests.Infrastructure;
using Ams.SharedKernel.Auditing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Ams.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public class AuditLogTests(ApiFixture fixture)
{
    private async Task<long> RecordAsync(string action)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IAuditLog>().RecordAsync(action, "member", "42", new { field = "name" });

        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand("SELECT id FROM audit.audit_log WHERE action = @a ORDER BY id DESC LIMIT 1", connection);
        command.Parameters.AddWithValue("a", action);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private async Task<PostgresException> ExecuteExpectingFailureAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync());
    }

    [Fact]
    public async Task Recorded_entries_are_stored_with_their_data()
    {
        await RecordAsync("test.recorded");

        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT entity, entity_id, data->>'field', actor_id FROM audit.audit_log WHERE action = 'test.recorded' LIMIT 1", connection);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal("member", reader.GetString(0));
        Assert.Equal("42", reader.GetString(1));
        Assert.Equal("name", reader.GetString(2));
        Assert.True(reader.IsDBNull(3)); // no HTTP request: anonymous/system
    }

    [Fact]
    public async Task Update_is_rejected_by_the_database()
    {
        var id = await RecordAsync("test.update");
        var error = await ExecuteExpectingFailureAsync($"UPDATE audit.audit_log SET action = 'tampered' WHERE id = {id}");
        Assert.Equal(PostgresErrorCodes.IntegrityConstraintViolation, error.SqlState);
        Assert.Contains("append-only", error.MessageText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Delete_and_truncate_are_rejected_by_the_database()
    {
        var id = await RecordAsync("test.delete");
        Assert.Equal(PostgresErrorCodes.IntegrityConstraintViolation, (await ExecuteExpectingFailureAsync($"DELETE FROM audit.audit_log WHERE id = {id}")).SqlState);
        Assert.Equal(PostgresErrorCodes.IntegrityConstraintViolation, (await ExecuteExpectingFailureAsync("TRUNCATE audit.audit_log")).SqlState);
    }

    [Fact]
    public async Task Retention_purges_rows_older_than_6_years_and_expired_legal_records_only()
    {
        var recent = await RecordAsync("test.retention.recent");
        await using (var connection = new NpgsqlConnection(fixture.ConnectionString))
        {
            await connection.OpenAsync();
            await using var insert = new NpgsqlCommand(
                "INSERT INTO audit.audit_log (occurred_at, action, entity) VALUES (now() - interval '7 years', 'test.retention.old', 'member'), (now() - interval '5 years', 'test.retention.young', 'member')", connection);
            await insert.ExecuteNonQueryAsync();
        }

        Guid expired;
        Guid kept;
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var store = scope.ServiceProvider.GetRequiredService<ILegalRecordStore>();
            expired = await store.StoreAsync("account", "retention-test", "erased_account", new { nif = "12345678Z" }, DateTimeOffset.UtcNow.AddDays(-1));
            kept = await store.StoreAsync("account", "retention-test", "erased_account", new { nif = "12345678Z" }, DateTimeOffset.UtcNow.AddYears(1));
            var (legal, rows) = await scope.ServiceProvider.GetRequiredService<Ams.Audit.Contracts.IAuditRetentionJob>().PurgeAsync();
            Assert.True(legal >= 1);
            Assert.True(rows >= 1);
        }

        await using var check = new NpgsqlConnection(fixture.ConnectionString);
        await check.OpenAsync();
        async Task<long> Count(string sql)
        {
            await using var command = new NpgsqlCommand(sql, check);
            return (long)(await command.ExecuteScalarAsync())!;
        }

        Assert.Equal(0, await Count("SELECT count(*) FROM audit.audit_log WHERE action = 'test.retention.old'"));
        Assert.Equal(1, await Count("SELECT count(*) FROM audit.audit_log WHERE action = 'test.retention.young'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM audit.audit_log WHERE id = {recent}"));
        Assert.Equal(0, await Count($"SELECT count(*) FROM audit.legal_records WHERE id = '{expired}'"));
        Assert.Equal(1, await Count($"SELECT count(*) FROM audit.legal_records WHERE id = '{kept}'"));
        Assert.Equal(0, await Count("SELECT count(*) FROM audit.legal_records WHERE payload LIKE '%12345678Z%'")); // encrypted
    }

    [Fact]
    public async Task The_purge_switch_does_not_allow_deleting_recent_rows()
    {
        var id = await RecordAsync("test.retention.guard");
        var error = await ExecuteExpectingFailureAsync($"BEGIN; SET LOCAL ams.audit_purge = 'on'; DELETE FROM audit.audit_log WHERE id = {id}; COMMIT;");
        Assert.Equal(PostgresErrorCodes.IntegrityConstraintViolation, error.SqlState);
    }

    [Fact]
    public async Task Sensitive_views_are_logged_as_sensitive_view()
    {
        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<ISensitiveAccessLog>().ViewedAsync("member", "7", "support request");
        }

        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT data->>'reason' FROM audit.audit_log WHERE action = 'sensitive.view' AND entity_id = '7'", connection);
        Assert.Equal("support request", await command.ExecuteScalarAsync());
    }
}
