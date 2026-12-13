using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Ams.Audit.Infrastructure;

internal sealed class AuditEntry
{
    public long Id { get; set; }

    public DateTimeOffset OccurredAt { get; set; }

    public string Action { get; set; } = string.Empty;

    public string Entity { get; set; } = string.Empty;

    public string? EntityId { get; set; }

    public Guid? ActorId { get; set; }

    /// <summary>Admin e-mail when the action came from the admin panel.</summary>
    public string? ActorEmail { get; set; }

    public Guid? ActingAsId { get; set; }

    public string? IpAddress { get; set; }

    public string? UserAgent { get; set; }

    /// <summary>JSON (jsonb). Never contains sensitive values.</summary>
    public string? Data { get; set; }
}

/// <summary>Small key/value state of the security alert job (cursor, last digest time, months already reviewed).</summary>
internal sealed class AlertState
{
    public string Key { get; set; } = string.Empty;

    public long? LongValue { get; set; }

    public DateTimeOffset? At { get; set; }
}

internal sealed class AuditDbContext(DbContextOptions<AuditDbContext> options, IDataProtectionProvider dataProtection) : DbContext(options)
{
    public const string Schema = "audit";

    public DbSet<AuditEntry> AuditLog => Set<AuditEntry>();

    public DbSet<AlertState> AlertStates => Set<AlertState>();

    public DbSet<LegalRecord> LegalRecords => Set<LegalRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.Entity<AuditEntry>(e =>
        {
            e.ToTable("audit_log");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).UseIdentityAlwaysColumn();
            e.Property(x => x.Action).HasMaxLength(100).IsRequired();
            e.Property(x => x.Entity).HasMaxLength(100).IsRequired();
            e.Property(x => x.EntityId).HasMaxLength(100);
            e.Property(x => x.ActorEmail).HasMaxLength(254);
            e.Property(x => x.IpAddress).HasMaxLength(45);
            e.Property(x => x.UserAgent).HasMaxLength(400);
            e.Property(x => x.Data).HasColumnType("jsonb");
            e.HasIndex(x => x.OccurredAt);
            e.HasIndex(x => new { x.Entity, x.EntityId });
            e.HasIndex(x => x.ActorId);
        });
        modelBuilder.Entity<AlertState>(e =>
        {
            e.ToTable("alert_state");
            e.HasKey(x => x.Key);
            e.Property(x => x.Key).HasMaxLength(64);
        });
        modelBuilder.Entity<LegalRecord>(e =>
        {
            e.ToTable("legal_records");
            e.HasKey(x => x.Id);
            e.Property(x => x.Entity).HasMaxLength(100).IsRequired();
            e.Property(x => x.EntityId).HasMaxLength(100).IsRequired();
            e.Property(x => x.Kind).HasMaxLength(100).IsRequired();
            e.Property(x => x.Payload).IsRequired()
                .HasConversion((ValueConverter)new EncryptedStringConverter(dataProtection.CreateProtector("Ams.Audit.legal_records.payload")));
            e.HasIndex(x => x.KeepUntil);
            e.HasIndex(x => new { x.Entity, x.EntityId });
        });
    }
}
