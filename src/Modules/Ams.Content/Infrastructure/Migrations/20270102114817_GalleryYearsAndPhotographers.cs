using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Content.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class GalleryYearsAndPhotographers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_galleries_slug",
                schema: "content",
                table: "galleries");

            migrationBuilder.AddColumn<string>(
                name: "photographer",
                schema: "content",
                table: "gallery_photos",
                type: "character varying(150)",
                maxLength: 150,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "year",
                schema: "content",
                table: "galleries",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            // Galleries made before the year folders (D-092) take the year of their date.
            migrationBuilder.Sql("UPDATE content.galleries SET year = EXTRACT(YEAR FROM date)::int;");

            migrationBuilder.CreateIndex(
                name: "ux_galleries_year_slug",
                schema: "content",
                table: "galleries",
                columns: new[] { "year", "slug" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_galleries_year_slug",
                schema: "content",
                table: "galleries");

            migrationBuilder.DropColumn(
                name: "photographer",
                schema: "content",
                table: "gallery_photos");

            migrationBuilder.DropColumn(
                name: "year",
                schema: "content",
                table: "galleries");

            migrationBuilder.CreateIndex(
                name: "ux_galleries_slug",
                schema: "content",
                table: "galleries",
                column: "slug",
                unique: true);
        }
    }
}
