using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ams.Content.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddGalleries : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "galleries",
                schema: "content",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    slug = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    title = table.Column<string>(type: "character varying(150)", maxLength: 150, nullable: false),
                    date = table.Column<DateOnly>(type: "date", nullable: false),
                    description = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: true),
                    drive_folder_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    published = table.Column<bool>(type: "boolean", nullable: false),
                    cover_photo_id = table.Column<Guid>(type: "uuid", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_synced_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    last_sync_error = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_galleries", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "gallery_photos",
                schema: "content",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    gallery_id = table.Column<Guid>(type: "uuid", nullable: false),
                    drive_file_id = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    md5 = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    file_name = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: false),
                    width = table.Column<int>(type: "integer", nullable: false),
                    height = table.Column<int>(type: "integer", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    hidden = table.Column<bool>(type: "boolean", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    updated_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_gallery_photos", x => x.id);
                    table.ForeignKey(
                        name: "fk_gallery_photos_galleries_gallery_id",
                        column: x => x.gallery_id,
                        principalSchema: "content",
                        principalTable: "galleries",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ux_galleries_drive_folder",
                schema: "content",
                table: "galleries",
                column: "drive_folder_id",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_galleries_slug",
                schema: "content",
                table: "galleries",
                column: "slug",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_gallery_photos_order",
                schema: "content",
                table: "gallery_photos",
                columns: new[] { "gallery_id", "position" });

            migrationBuilder.CreateIndex(
                name: "ux_gallery_photos_drive_file",
                schema: "content",
                table: "gallery_photos",
                columns: new[] { "gallery_id", "drive_file_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "gallery_photos",
                schema: "content");

            migrationBuilder.DropTable(
                name: "galleries",
                schema: "content");
        }
    }
}
