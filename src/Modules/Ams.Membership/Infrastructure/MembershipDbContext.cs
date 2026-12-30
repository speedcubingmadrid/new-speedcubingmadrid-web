using Ams.SharedKernel.Outbox;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Ams.Membership.Infrastructure;

internal sealed class MembershipDbContext(DbContextOptions<MembershipDbContext> options, IDataProtectionProvider dataProtection)
    : DbContext(options)
{
    public const string Schema = "membership";

    public DbSet<Member> Members => Set<Member>();

    public DbSet<Consent> Consents => Set<Consent>();

    public DbSet<MembershipPeriod> Periods => Set<MembershipPeriod>();

    public DbSet<Subscription> Subscriptions => Set<Subscription>();

    public DbSet<Payment> Payments => Set<Payment>();

    public DbSet<StripeEvent> StripeEvents => Set<StripeEvent>();

    public DbSet<DeletionRequest> DeletionRequests => Set<DeletionRequest>();

    public DbSet<RetentionNotice> RetentionNotices => Set<RetentionNotice>();

    public DbSet<GroupSyncAddress> GroupSyncAddresses => Set<GroupSyncAddress>();

    public DbSet<GroupSyncRun> GroupSyncRuns => Set<GroupSyncRun>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.AddOutbox();

        modelBuilder.Entity<Member>(e =>
        {
            e.ToTable("members", t =>
            {
                t.HasCheckConstraint("ck_members_level", "level IS NULL OR level IN ('socio', 'fundador')");
                t.HasCheckConstraint("ck_members_source", "source IS NULL OR source IN ('stripe', 'manual', 'migrated')");
            });
            e.HasKey(m => m.AccountId);
            e.Property(m => m.AccountId).ValueGeneratedNever();
            Encrypted(e.Property(m => m.Nif), "nif");
            Encrypted(e.Property(m => m.Phone), "phone");
            Encrypted(e.Property(m => m.GuardianName), "guardian_name");
            Encrypted(e.Property(m => m.GuardianNif), "guardian_nif");
            Encrypted(e.Property(m => m.GuardianEmail), "guardian_email");
            Encrypted(e.Property(m => m.GuardianPhone), "guardian_phone");
            e.Property(m => m.Level).HasMaxLength(20);
            e.Property(m => m.Source).HasMaxLength(20);
            e.Property(m => m.HistoricalSinceReason).HasMaxLength(500);
            e.Property(m => m.StripeCustomerId).HasMaxLength(64);
            e.Property(m => m.CustomerInGuardianName).HasDefaultValue(false);
            e.Property(m => m.CheckoutSessionId).HasMaxLength(255);
            e.HasIndex(m => m.StripeCustomerId).IsUnique().HasFilter("stripe_customer_id IS NOT NULL");
            e.Ignore(m => m.HasGuardianData);
        });

        modelBuilder.Entity<Consent>(e =>
        {
            e.ToTable("consents", t => t.HasCheckConstraint(
                "ck_consents_type",
                "type IN ('data_processing', 'telegram', 'photos', 'publish_data', 'newsletter')"));
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).ValueGeneratedNever();
            e.Property(c => c.Type).HasMaxLength(30).IsRequired();
            e.Property(c => c.TextVersion).HasMaxLength(20).IsRequired();
            e.Property(c => c.IpHash).HasMaxLength(64);
            e.HasIndex(c => new { c.AccountId, c.Type, c.GivenAt });
        });

        ConfigureBilling(modelBuilder);
        ConfigurePrivacy(modelBuilder);
    }

    private void ConfigurePrivacy(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<DeletionRequest>(e =>
        {
            e.ToTable("deletion_requests", t =>
            {
                t.HasCheckConstraint("ck_deletion_requests_status", "status IN ('open', 'handled')");
                t.HasCheckConstraint("ck_deletion_requests_outcome", "outcome IS NULL OR outcome IN ('erased', 'rejected', 'handled')");
            });
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).ValueGeneratedNever();
            Encrypted(e.Property(r => r.Reason), "reason", "deletion_requests", maxLength: 2000);
            e.Property(r => r.Status).HasMaxLength(20).IsRequired();
            e.Property(r => r.Outcome).HasMaxLength(20);
            e.Property(r => r.HandledByEmail).HasMaxLength(254);
            e.Property(r => r.HandledNote).HasMaxLength(500);
            e.HasIndex(r => r.AccountId).IsUnique().HasFilter("status = 'open'").HasDatabaseName("ux_deletion_requests_open_per_account");
            e.HasIndex(r => r.RequestedAt);
        });

        modelBuilder.Entity<RetentionNotice>(e =>
        {
            e.ToTable("retention_notices");
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).ValueGeneratedNever();
            e.Property(r => r.Kind).HasMaxLength(30).IsRequired();
            e.HasIndex(r => new { r.AccountId, r.Kind }).IsUnique();
        });

        modelBuilder.Entity<GroupSyncAddress>(e =>
        {
            e.ToTable("group_sync_addresses");
            e.HasKey(a => new { a.GroupEmail, a.Email });
            e.Property(a => a.GroupEmail).HasMaxLength(254);
            e.Property(a => a.Email).HasMaxLength(254);
        });

        modelBuilder.Entity<GroupSyncRun>(e =>
        {
            e.ToTable("group_sync_runs");
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).ValueGeneratedNever();
            e.Property(r => r.GroupEmail).HasMaxLength(254).IsRequired();
            e.Property(r => r.Error).HasMaxLength(500);
            e.HasIndex(r => r.RunAt);
        });
    }

    private void ConfigureBilling(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<MembershipPeriod>(e =>
        {
            e.ToTable("membership_periods", t =>
            {
                t.HasCheckConstraint("ck_membership_periods_range", "ends_at > starts_at");
                t.HasCheckConstraint("ck_membership_periods_cause", "cause IN ('join', 'renewal', 'manual', 'migrated')");
                t.HasCheckConstraint("ck_membership_periods_end_cause", "end_cause IS NULL OR end_cause IN ('expired', 'cancelled', 'terminated')");
            });
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).ValueGeneratedNever();
            e.Property(p => p.Cause).HasMaxLength(20).IsRequired();
            e.Property(p => p.EndCause).HasMaxLength(20);
            e.Property(p => p.EndReason).HasMaxLength(500);
            e.Property(p => p.Version).HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
            e.HasIndex(p => new { p.AccountId, p.StartsAt }).IsUnique();
            e.HasIndex(p => new { p.AccountId, p.EndsAt });
            // Expiry job: open periods that already ended.
            e.HasIndex(p => p.EndsAt).HasFilter("closed_at IS NULL").HasDatabaseName("ix_membership_periods_open_ends_at");
        });

        modelBuilder.Entity<Subscription>(e =>
        {
            e.ToTable("subscriptions", t => t.HasCheckConstraint(
                "ck_subscriptions_status",
                "status IN ('incomplete', 'incomplete_expired', 'trialing', 'active', 'past_due', 'canceled', 'unpaid', 'paused')"));
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).ValueGeneratedNever();
            e.Property(s => s.StripeCustomerId).HasMaxLength(64).IsRequired();
            e.Property(s => s.StripeSubscriptionId).HasMaxLength(64).IsRequired();
            e.Property(s => s.Status).HasMaxLength(30).IsRequired();
            e.Property(s => s.Version).HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
            e.HasIndex(s => s.StripeSubscriptionId).IsUnique();
            e.HasIndex(s => s.AccountId);
            e.HasIndex(s => s.StripeCustomerId);
        });

        modelBuilder.Entity<Payment>(e =>
        {
            e.ToTable("payments", t =>
            {
                t.HasCheckConstraint("ck_payments_kind", "kind IN ('membership', 'donation')");
                t.HasCheckConstraint("ck_payments_source", "source IN ('stripe', 'manual')");
                t.HasCheckConstraint("ck_payments_status", "status IN ('paid', 'partially_refunded', 'refunded', 'failed')");
                t.HasCheckConstraint("ck_payments_amounts", "amount_gross >= 0 AND stripe_fee >= 0 AND tax_amount >= 0 AND refunded_amount >= 0 AND refunded_amount <= amount_gross");
                t.HasCheckConstraint("ck_payments_stripe_ids", "source <> 'stripe' OR stripe_invoice_id IS NOT NULL OR kind = 'donation'");
            });
            e.HasKey(p => p.Id);
            e.Property(p => p.Id).ValueGeneratedNever();
            e.Property(p => p.Kind).HasMaxLength(20).IsRequired();
            e.Property(p => p.Source).HasMaxLength(20).IsRequired();
            e.Property(p => p.Method).HasMaxLength(20);
            e.Property(p => p.StripeInvoiceId).HasMaxLength(64);
            e.Property(p => p.StripeChargeId).HasMaxLength(64);
            e.Property(p => p.StripePaymentIntentId).HasMaxLength(64);
            e.Property(p => p.StripeBalanceTransactionId).HasMaxLength(64);
            e.Property(p => p.ReceiptNumber).HasMaxLength(100);
            e.Property(p => p.ReceiptUrl).HasMaxLength(500);
            e.Property(p => p.AmountGross).HasPrecision(12, 2);
            e.Property(p => p.StripeFee).HasPrecision(12, 2);
            e.Property(p => p.AmountNet).HasPrecision(12, 2);
            e.Property(p => p.TaxRate).HasPrecision(5, 2);
            e.Property(p => p.TaxAmount).HasPrecision(12, 2);
            e.Property(p => p.RefundedAmount).HasPrecision(12, 2);
            e.Property(p => p.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
            e.Property(p => p.PayerName).HasMaxLength(200);
            Encrypted(e.Property(p => p.PayerNif), "payer_nif", "payments");
            e.Property(p => p.Status).HasMaxLength(20).IsRequired();
            e.HasIndex(p => p.StripeInvoiceId).IsUnique();
            e.HasIndex(p => p.StripeChargeId).IsUnique();
            e.HasIndex(p => new { p.AccountId, p.PaidAt });
        });

        modelBuilder.Entity<StripeEvent>(e =>
        {
            e.ToTable("stripe_events");
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).HasMaxLength(255).ValueGeneratedNever();
            e.Property(s => s.Type).HasMaxLength(100).IsRequired();
            e.Property(s => s.Payload).HasColumnType("jsonb").IsRequired();
            e.Property(s => s.Error).HasMaxLength(2000);
            e.HasIndex(s => s.ReceivedAt).HasFilter("processed_at IS NULL").HasDatabaseName("ix_stripe_events_unprocessed");
        });
    }

    private void Encrypted(Microsoft.EntityFrameworkCore.Metadata.Builders.PropertyBuilder<string?> property, string column, string table = "members", int maxLength = 500) =>
        property.HasMaxLength(maxLength)
            .HasConversion((Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter)new EncryptedStringConverter(dataProtection.CreateProtector($"Ams.Membership.{table}.{column}")));
}
