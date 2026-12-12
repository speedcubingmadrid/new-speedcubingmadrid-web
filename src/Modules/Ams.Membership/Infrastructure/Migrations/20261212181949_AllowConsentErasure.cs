using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Membership.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AllowConsentErasure : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Still append-only for everything else; TRUNCATE stays forbidden.
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION membership.forbid_consents_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    -- Account erasure (board decision 2026-12-12): AccountErasureService sets ams.erasure for its
                    -- transaction; it deletes the person's rows and clears ip_hash of rows given for others.
                    IF current_setting('ams.erasure', true) = 'on' THEN
                        IF TG_OP = 'DELETE' THEN
                            RETURN OLD;
                        END IF;
                        IF TG_OP = 'UPDATE' AND NEW.ip_hash IS NULL
                            AND (NEW.id, NEW.account_id, NEW.type, NEW.granted, NEW.text_version, NEW.given_by_account_id, NEW.given_by_guardian, NEW.given_at)
                                IS NOT DISTINCT FROM (OLD.id, OLD.account_id, OLD.type, OLD.granted, OLD.text_version, OLD.given_by_account_id, OLD.given_by_guardian, OLD.given_at) THEN
                            RETURN NEW;
                        END IF;
                    END IF;
                    RAISE EXCEPTION 'membership.consents is append-only (% not allowed)', TG_OP
                        USING ERRCODE = 'integrity_constraint_violation';
                END;
                $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION membership.forbid_consents_change() RETURNS trigger
                LANGUAGE plpgsql AS $$
                BEGIN
                    RAISE EXCEPTION 'membership.consents is append-only (% not allowed)', TG_OP
                        USING ERRCODE = 'integrity_constraint_violation';
                END;
                $$;
                """);
        }
    }
}
