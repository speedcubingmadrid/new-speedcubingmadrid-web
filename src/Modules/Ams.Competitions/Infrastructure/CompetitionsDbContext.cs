using Ams.Competitions.Domain;
using Ams.SharedKernel.Outbox;
using Microsoft.EntityFrameworkCore;

namespace Ams.Competitions.Infrastructure;

internal sealed class CompetitionsDbContext(DbContextOptions<CompetitionsDbContext> options) : DbContext(options)
{
    public const string Schema = "competitions";

    public DbSet<Competition> Competitions => Set<Competition>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.AddOutbox();

        modelBuilder.Entity<Competition>(b =>
        {
            b.ToTable("competitions");
            b.HasKey(c => c.Id);
            b.Property(c => c.Id).HasColumnName("wca_id").HasMaxLength(64).ValueGeneratedNever();
            b.Property(c => c.Name).HasMaxLength(200).IsRequired();
            b.Property(c => c.City).HasMaxLength(200).IsRequired();
            b.Property(c => c.CountryIso2).HasMaxLength(2).IsFixedLength().IsRequired();
            b.Property(c => c.StartDate).HasColumnType("date");
            b.Property(c => c.EndDate).HasColumnType("date");
            b.Property(c => c.Url).HasMaxLength(500);
            b.Property(c => c.Raw).HasColumnType("jsonb").IsRequired();
            b.Ignore(c => c.IsCancelled);
            b.Ignore(c => c.PublicUrl);
            b.HasIndex(c => c.StartDate).HasDatabaseName("ix_competitions_start_date");
        });
    }
}
