using Microsoft.EntityFrameworkCore;
using Ams.SharedKernel.Outbox;

namespace Ams.Content.Infrastructure;

internal sealed class ContentDbContext(DbContextOptions<ContentDbContext> options) : DbContext(options)
{
    public const string Schema = "content";

    public DbSet<Gallery> Galleries => Set<Gallery>();

    public DbSet<GalleryPhoto> GalleryPhotos => Set<GalleryPhoto>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.AddOutbox();

        modelBuilder.Entity<Gallery>(b =>
        {
            b.ToTable("galleries");
            b.HasKey(g => g.Id);
            b.Property(g => g.Slug).HasMaxLength(120).IsRequired();
            b.HasIndex(g => new { g.Year, g.Slug }).IsUnique().HasDatabaseName("ux_galleries_year_slug");
            b.Property(g => g.Title).HasMaxLength(150).IsRequired();
            b.Property(g => g.Description).HasMaxLength(2000);
            b.Property(g => g.DriveFolderId).HasMaxLength(200).IsRequired();
            b.HasIndex(g => g.DriveFolderId).IsUnique().HasDatabaseName("ux_galleries_drive_folder");
            b.Property(g => g.LastSyncError).HasMaxLength(500);
            b.HasMany(g => g.Photos).WithOne().HasForeignKey(p => p.GalleryId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<GalleryPhoto>(b =>
        {
            b.ToTable("gallery_photos");
            b.HasKey(p => p.Id);
            b.Property(p => p.DriveFileId).HasMaxLength(200).IsRequired();
            b.Property(p => p.Md5).HasMaxLength(64).IsRequired();
            b.Property(p => p.FileName).HasMaxLength(300).IsRequired();
            b.Property(p => p.Photographer).HasMaxLength(150);
            b.HasIndex(p => new { p.GalleryId, p.DriveFileId }).IsUnique().HasDatabaseName("ux_gallery_photos_drive_file");
            b.HasIndex(p => new { p.GalleryId, p.Position }).HasDatabaseName("ix_gallery_photos_order");
        });
    }
}
