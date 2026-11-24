using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Membership.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddMembersAndConsents : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "consents",
                schema: "membership",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    type = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    granted = table.Column<bool>(type: "boolean", nullable: false),
                    text_version = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    given_by_account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    given_by_guardian = table.Column<bool>(type: "boolean", nullable: false),
                    given_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ip_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_consents", x => x.id);
                    table.CheckConstraint("ck_consents_type", "type IN ('data_processing', 'telegram', 'photos', 'publish_data', 'newsletter')");
                });

            migrationBuilder.CreateTable(
                name: "members",
                schema: "membership",
                columns: table => new
                {
                    account_id = table.Column<Guid>(type: "uuid", nullable: false),
                    nif = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    phone = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    guardian_name = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    guardian_nif = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    guardian_email = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    guardian_phone = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    guardian_kept_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    historical_since = table.Column<DateOnly>(type: "date", nullable: true),
                    level = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_members", x => x.account_id);
                    table.CheckConstraint("ck_members_level", "level IS NULL OR level IN ('socio', 'fundador')");
                    table.CheckConstraint("ck_members_source", "source IS NULL OR source IN ('stripe', 'manual', 'migrated')");
                });

            migrationBuilder.CreateIndex(
                name: "ix_consents_account_id_type_given_at",
                schema: "membership",
                table: "consents",
                columns: new[] { "account_id", "type", "given_at" });

            // Append-only consent history: no UPDATE, DELETE or TRUNCATE, enforced in the database (same pattern as audit.audit_log).
            // An erasure request is a deliberate operator action (drop the trigger in a reviewed migration), never application code.
            migrationBuilder.Sql("""
                CREATE FUNCTION membership.forbid_consents_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'membership.consents is append-only (% not allowed)', TG_OP
                        USING ERRCODE = 'integrity_constraint_violation';
                END;
                $$;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER consents_no_update_delete
                BEFORE UPDATE OR DELETE ON membership.consents
                FOR EACH ROW EXECUTE FUNCTION membership.forbid_consents_change();
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER consents_no_truncate
                BEFORE TRUNCATE ON membership.consents
                FOR EACH STATEMENT EXECUTE FUNCTION membership.forbid_consents_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS consents_no_truncate ON membership.consents;");
            migrationBuilder.Sql("DROP TRIGGER IF EXISTS consents_no_update_delete ON membership.consents;");
            migrationBuilder.Sql("DROP FUNCTION IF EXISTS membership.forbid_consents_change();");

            migrationBuilder.DropTable(
                name: "consents",
                schema: "membership");

            migrationBuilder.DropTable(
                name: "members",
                schema: "membership");
        }
    }
}
