using Ams.Messaging.Domain;
using Ams.SharedKernel.Outbox;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Ams.Messaging.Infrastructure;

internal sealed class MessagingDbContext(DbContextOptions<MessagingDbContext> options, IDataProtectionProvider dataProtection)
    : DbContext(options)
{
    public const string Schema = "messaging";

    public DbSet<EmailLog> EmailLog => Set<EmailLog>();

    public DbSet<EmailBounce> EmailBounces => Set<EmailBounce>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.AddOutbox();

        modelBuilder.Entity<EmailLog>(e =>
        {
            e.ToTable("email_log", t => t.HasCheckConstraint("ck_email_log_status", "status IN ('queued', 'sent', 'failed', 'skipped')"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Template).HasMaxLength(200).IsRequired();
            e.Property(x => x.Category).HasMaxLength(50).IsRequired();
            Encrypted(e.Property(x => x.Recipients), "recipients");
            Encrypted(e.Property(x => x.Subject), "subject");
            Encrypted(e.Property(x => x.ReplyTo), "reply_to");
            Encrypted(e.Property(x => x.ModelJson), "model");
            e.Property(x => x.Status).HasMaxLength(20).IsRequired();
            e.Property(x => x.LastError).HasMaxLength(200);
            e.Property(x => x.DeduplicationKey).HasMaxLength(200);
            e.HasIndex(x => x.DeduplicationKey).IsUnique().HasFilter("deduplication_key IS NOT NULL");
            e.HasIndex(x => x.AccountId);
            e.HasIndex(x => x.CreatedAt);
        });

        modelBuilder.Entity<EmailBounce>(e =>
        {
            e.ToTable("email_bounces");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.GmailMessageId).HasMaxLength(100).IsRequired();
            e.Property(x => x.Recipient).HasConversion((ValueConverter)new EncryptedStringConverter(dataProtection.CreateProtector("Ams.Messaging.email_bounces.recipient")));
            e.Property(x => x.Status).HasMaxLength(20);
            e.HasIndex(x => x.GmailMessageId);
            e.HasIndex(x => x.CreatedAt);
        });
    }

    /// <summary>Encrypted columns are unbounded <c>text</c>: recipients and models have no useful size limit.</summary>
    private void Encrypted<T>(PropertyBuilder<T> property, string column) =>
        property.HasConversion((ValueConverter)new EncryptedStringConverter(dataProtection.CreateProtector($"Ams.Messaging.email_log.{column}")));
}
