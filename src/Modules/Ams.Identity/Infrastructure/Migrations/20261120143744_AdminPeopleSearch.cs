using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Identity.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AdminPeopleSearch : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // accounts.xmin is the PostgreSQL system column (optimistic concurrency token of the model): nothing to add.

            // Admin people search: accent-insensitive substring search over non-sensitive columns (names, user name, WCA ID, e-mails).
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS unaccent SCHEMA public;");
            migrationBuilder.Sql("CREATE EXTENSION IF NOT EXISTS pg_trgm SCHEMA public;");

            // unaccent() is only STABLE; an index expression must be IMMUTABLE, hence this wrapper (dictionary pinned).
            migrationBuilder.Sql("""
                CREATE FUNCTION identity.immutable_unaccent(text) RETURNS text
                LANGUAGE sql IMMUTABLE PARALLEL SAFE STRICT
                AS $$ SELECT public.unaccent('public.unaccent'::regdictionary, $1) $$;
                """);

            migrationBuilder.Sql("CREATE INDEX ix_accounts_search_name ON identity.accounts USING gin (identity.immutable_unaccent(lower(first_name || ' ' || last_name)) public.gin_trgm_ops);");
            migrationBuilder.Sql("CREATE INDEX ix_accounts_username_trgm ON identity.accounts USING gin (username public.gin_trgm_ops);");
            migrationBuilder.Sql("CREATE INDEX ix_accounts_wca_id_trgm ON identity.accounts USING gin (lower(wca_id) public.gin_trgm_ops);");
            migrationBuilder.Sql("CREATE INDEX ix_accounts_contact_email_trgm ON identity.accounts USING gin (lower(contact_email) public.gin_trgm_ops);");
            migrationBuilder.Sql("CREATE INDEX ix_credentials_login_email_trgm ON identity.credentials USING gin (login_email public.gin_trgm_ops);");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DROP INDEX identity.ix_credentials_login_email_trgm;");
            migrationBuilder.Sql("DROP INDEX identity.ix_accounts_contact_email_trgm;");
            migrationBuilder.Sql("DROP INDEX identity.ix_accounts_wca_id_trgm;");
            migrationBuilder.Sql("DROP INDEX identity.ix_accounts_username_trgm;");
            migrationBuilder.Sql("DROP INDEX identity.ix_accounts_search_name;");
            migrationBuilder.Sql("DROP FUNCTION identity.immutable_unaccent(text);");
            // The extensions stay: other schemas may use them.
        }
    }
}
