using Ams.Api.IntegrationTests.Infrastructure;
using Npgsql;

namespace Ams.Api.IntegrationTests;

[Collection(ApiTestGroup.Name)]
public class MigrationsTests(ApiFixture fixture)
{
    public static TheoryData<string> OutboxSchemas => new() { "identity", "membership", "content", "messaging", "competitions" };

    private async Task<bool> TableExists(string schema, string table)
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(
            "SELECT count(*) FROM information_schema.tables WHERE table_schema = @s AND table_name = @t", connection);
        command.Parameters.AddWithValue("s", schema);
        command.Parameters.AddWithValue("t", table);
        return (long)(await command.ExecuteScalarAsync())! == 1;
    }

    [Theory]
    [MemberData(nameof(OutboxSchemas))]
    public async Task Module_schema_has_its_history_table_and_outbox(string schema)
    {
        Assert.True(await TableExists(schema, "__ef_migrations_history"));
        Assert.True(await TableExists(schema, "outbox_messages"));
    }

    [Fact]
    public async Task Identity_schema_has_the_account_roles()
    {
        Assert.True(await TableExists("identity", "account_roles"));
    }

    [Fact]
    public async Task Messaging_schema_has_the_email_log()
    {
        Assert.True(await TableExists("messaging", "email_log"));
        Assert.True(await TableExists("messaging", "email_bounces"));
    }

    [Fact]
    public async Task Membership_schema_has_the_privacy_tables()
    {
        Assert.True(await TableExists("membership", "deletion_requests"));
        Assert.True(await TableExists("membership", "retention_notices"));
    }

    [Fact]
    public async Task Content_schema_has_the_gallery_tables()
    {
        Assert.True(await TableExists("content", "galleries"));
        Assert.True(await TableExists("content", "gallery_photos"));
    }

    [Fact]
    public async Task League_schema_has_its_tables()
    {
        foreach (var table in new[] { "seasons", "season_competitions", "participants", "sor_ams_snapshots", "max_rankings_snapshots", "competition_results", "standings", "manual_adjustments", "opt_outs", "person_ranks", "jobs", "family_requests", "removed_competitions", "wca_reminders", "competition_reminders", "wca_matches" })
        {
            Assert.True(await TableExists("league", table), table);
        }

        Assert.True(await TableExists("competitions", "results_snapshots"));
    }

    [Fact]
    public async Task Audit_schema_has_the_audit_log()
    {
        Assert.True(await TableExists("audit", "__ef_migrations_history"));
        Assert.True(await TableExists("audit", "audit_log"));
        Assert.True(await TableExists("audit", "legal_records"));
    }

    [Fact]
    public async Task Initial_migration_is_recorded_for_every_module()
    {
        await using var connection = new NpgsqlConnection(fixture.ConnectionString);
        await connection.OpenAsync();
        foreach (var schema in new[] { "identity", "membership", "content", "messaging", "competitions", "audit" })
        {
            await using var command = new NpgsqlCommand(
                $"SELECT count(*) FROM {schema}.__ef_migrations_history WHERE migration_id LIKE '%InitialCreate'", connection);
            Assert.Equal(1L, await command.ExecuteScalarAsync());
        }
    }
}
