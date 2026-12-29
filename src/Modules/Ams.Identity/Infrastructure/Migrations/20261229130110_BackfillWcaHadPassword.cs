using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Identity.Infrastructure.Migrations
{
    /// <summary>
    /// WCA links made before <c>had_password</c> existed got <c>false</c>. Linking clears the password hash, so the column cannot be
    /// rebuilt from it. A WCA sign-up stamps the credential and the external login with the same instant, while a link is added
    /// to a credential that already existed: a credential older than its WCA login was therefore a link.
    /// </summary>
    public partial class BackfillWcaHadPassword : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE identity.external_logins e
                SET had_password = true
                FROM identity.credentials c
                WHERE c.account_id = e.account_id
                  AND e.provider = 'wca'
                  AND e.had_password = false
                  AND c.created_at < e.created_at;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Data only: nothing to undo.
        }
    }
}
