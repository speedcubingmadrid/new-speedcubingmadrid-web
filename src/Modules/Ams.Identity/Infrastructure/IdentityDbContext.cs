using Ams.SharedKernel.Outbox;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Ams.Identity.Infrastructure;

/// <summary>
/// Identity schema. Not an ASP.NET <c>IdentityDbContext</c>: only the credential table is mapped, so no role, claim,
/// login or token tables exist (<c>UserOnlyStore</c> never touches them for the features we use).
/// </summary>
internal sealed class IdentityDbContext(DbContextOptions<IdentityDbContext> options, IDataProtectionProvider dataProtection)
    : DbContext(options)
{
    public const string Schema = "identity";

    public DbSet<Account> Accounts => Set<Account>();

    public DbSet<ApplicationCredential> Credentials => Set<ApplicationCredential>();

    public DbSet<Session> Sessions => Set<Session>();

    public DbSet<ExternalLogin> ExternalLogins => Set<ExternalLogin>();

    public DbSet<Guardianship> Guardianships => Set<Guardianship>();

    public DbSet<EmailToken> EmailTokens => Set<EmailToken>();

    public DbSet<KnownDevice> KnownDevices => Set<KnownDevice>();

    public DbSet<AccountRole> AccountRoles => Set<AccountRole>();

    public DbSet<RecoveryCode> RecoveryCodes => Set<RecoveryCode>();

    public DbSet<WcaConflict> WcaConflicts => Set<WcaConflict>();

    public DbSet<DuplicateDismissal> DuplicateDismissals => Set<DuplicateDismissal>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema(Schema);
        modelBuilder.AddOutbox();

        modelBuilder.Entity<Account>(e =>
        {
            e.ToTable("accounts", t => t.HasCheckConstraint("ck_accounts_username_format", "username ~ '^[a-z0-9._]{3,30}$'"));
            e.HasKey(a => a.Id);
            e.Property(a => a.Id).ValueGeneratedNever();
            e.Property(a => a.Username).HasMaxLength(30).IsRequired();
            e.Property(a => a.FirstName).HasMaxLength(60).IsRequired();
            e.Property(a => a.LastName).HasMaxLength(60).IsRequired();
            e.Property(a => a.BirthDate)
                .HasMaxLength(500)
                .HasConversion(new EncryptedDateConverter(dataProtection.CreateProtector("Ams.Identity.accounts.birth_date")));
            e.Property(a => a.ContactEmail).HasMaxLength(254);
            e.Property(a => a.WcaId).HasMaxLength(10);
            e.Property(a => a.WcaName).HasMaxLength(200);
            e.Property(a => a.Country).HasMaxLength(2);
            e.Property(a => a.AvatarUrl).HasMaxLength(500);
            e.Property(a => a.Version).HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
            e.HasIndex(a => a.Username).IsUnique();
            e.HasIndex(a => a.WcaId).IsUnique().HasFilter("wca_id IS NOT NULL");
            e.HasIndex(a => a.WcaUserId).IsUnique().HasFilter("wca_user_id IS NOT NULL");
        });

        modelBuilder.Entity<ApplicationCredential>(e =>
        {
            e.ToTable("credentials", t => t.HasCheckConstraint("ck_credentials_login_email_lower", "login_email = lower(login_email)"));
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).ValueGeneratedNever();
            e.Ignore(c => c.Email);
            e.Ignore(c => c.NormalizedEmail);
            e.Ignore(c => c.PhoneNumber);
            e.Ignore(c => c.PhoneNumberConfirmed);
            e.Property(c => c.UserName).HasColumnName("login_email").HasMaxLength(254).IsRequired();
            e.Property(c => c.NormalizedUserName).HasColumnName("normalized_login_email").HasMaxLength(254).IsRequired();
            e.Property(c => c.EmailConfirmed).HasColumnName("email_confirmed");
            e.Property(c => c.SecurityStamp).HasMaxLength(64);
            e.Property(c => c.ConcurrencyStamp).HasMaxLength(64).IsConcurrencyToken();
            e.Property(c => c.TotpSecret).HasMaxLength(500).HasConversion((ValueConverter)new EncryptedStringConverter(dataProtection.CreateProtector("Ams.Identity.credentials.totp_secret")));
            e.HasIndex(c => c.UserName).IsUnique();
            e.HasIndex(c => c.NormalizedUserName).IsUnique();
            e.HasIndex(c => c.AccountId).IsUnique();
            e.HasOne<Account>().WithOne().HasForeignKey<ApplicationCredential>(c => c.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Session>(e =>
        {
            e.ToTable("sessions");
            e.HasKey(s => s.Id);
            e.Property(s => s.Id).ValueGeneratedNever();
            e.Property(s => s.IpHash).HasMaxLength(64);
            e.Property(s => s.UserAgent).HasMaxLength(400);
            e.Property(s => s.DeviceId).HasMaxLength(64);
            e.HasIndex(s => s.AccountId);
            e.HasIndex(s => s.CredentialId);
            e.HasOne<Account>().WithMany().HasForeignKey(s => s.AccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<ApplicationCredential>().WithMany().HasForeignKey(s => s.CredentialId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(s => s.ActingAsAccountId);
            e.HasOne<Account>().WithMany().HasForeignKey(s => s.ActingAsAccountId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<ExternalLogin>(e =>
        {
            e.ToTable("external_logins");
            e.HasKey(x => x.Id);
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Provider).HasMaxLength(30).IsRequired();
            e.Property(x => x.ProviderKey).HasMaxLength(200).IsRequired();
            e.HasIndex(x => new { x.Provider, x.ProviderKey }).IsUnique();
            e.HasIndex(x => new { x.AccountId, x.Provider }).IsUnique();
            e.HasOne<Account>().WithMany().HasForeignKey(x => x.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Guardianship>(e =>
        {
            e.ToTable("guardianships");
            e.HasKey(g => g.Id);
            e.Property(g => g.Id).ValueGeneratedNever();
            e.Property(g => g.Status).HasMaxLength(20).HasConversion(new GuardianshipStatusConverter());
            e.Property(g => g.EndedReason).HasMaxLength(200);
            e.HasIndex(g => g.WardAccountId);
            e.HasIndex(g => new { g.GuardianAccountId, g.WardAccountId }).IsUnique().HasFilter("status <> 'ended'");
            e.HasOne<Account>().WithMany().HasForeignKey(g => g.GuardianAccountId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Account>().WithMany().HasForeignKey(g => g.WardAccountId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<WcaConflict>(e =>
        {
            e.ToTable("wca_conflicts");
            e.HasKey(c => c.Id);
            e.Property(c => c.Id).ValueGeneratedNever();
            e.Property(c => c.Kind).HasMaxLength(20).IsRequired();
            e.Property(c => c.WcaId).HasMaxLength(10);
            e.Property(c => c.ReviewedByEmail).HasMaxLength(254);
            e.HasIndex(c => c.ReviewedAt);
            e.HasOne<Account>().WithMany().HasForeignKey(c => c.OwnerAccountId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Account>().WithMany().HasForeignKey(c => c.AttemptedAccountId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<DuplicateDismissal>(e =>
        {
            e.ToTable("duplicate_dismissals");
            e.HasKey(d => new { d.AccountA, d.AccountB });
            e.Property(d => d.DismissedByEmail).HasMaxLength(254);
            e.HasOne<Account>().WithMany().HasForeignKey(d => d.AccountA).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Account>().WithMany().HasForeignKey(d => d.AccountB).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<EmailToken>(e =>
        {
            e.ToTable("email_tokens");
            e.HasKey(t => t.Id);
            e.Property(t => t.Id).ValueGeneratedNever();
            e.Property(t => t.Purpose).HasMaxLength(30).HasConversion(new EmailTokenPurposeConverter());
            e.Property(t => t.TokenHash).HasMaxLength(64).IsRequired();
            e.Property(t => t.NewEmail).HasMaxLength(254);
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.HasIndex(t => new { t.AccountId, t.Purpose });
            e.HasOne<Account>().WithMany().HasForeignKey(t => t.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AccountRole>(e =>
        {
            e.ToTable("account_roles", t =>
            {
                t.HasCheckConstraint("ck_account_roles_role", "role IN ('board', 'content_editor')");
                t.HasCheckConstraint("ck_account_roles_source", "source IN ('manual', 'admin_login')");
            });
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).ValueGeneratedNever();
            e.Property(r => r.Role).HasMaxLength(30).IsRequired();
            e.Property(r => r.GrantedByEmail).HasMaxLength(254);
            e.Property(r => r.Source).HasMaxLength(20).IsRequired();
            e.HasIndex(r => new { r.AccountId, r.Role }).IsUnique();
            e.HasOne<Account>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RecoveryCode>(e =>
        {
            e.ToTable("recovery_codes");
            e.HasKey(r => r.Id);
            e.Property(r => r.Id).ValueGeneratedNever();
            e.Property(r => r.CodeHash).HasMaxLength(64).IsRequired();
            e.HasIndex(r => new { r.AccountId, r.CodeHash }).IsUnique();
            e.HasOne<Account>().WithMany().HasForeignKey(r => r.AccountId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<KnownDevice>(e =>
        {
            e.ToTable("known_devices");
            e.HasKey(d => d.Id);
            e.Property(d => d.Id).ValueGeneratedNever();
            e.Property(d => d.DeviceId).HasMaxLength(64).IsRequired();
            e.Property(d => d.UserAgent).HasMaxLength(400);
            e.HasIndex(d => new { d.AccountId, d.DeviceId }).IsUnique();
            e.HasOne<Account>().WithMany().HasForeignKey(d => d.AccountId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}

/// <summary>Stored as <c>invited</c>, <c>active</c>, <c>ended</c>.</summary>
internal sealed class GuardianshipStatusConverter()
    : ValueConverter<GuardianshipStatus, string>(
        v => v.ToString().ToLowerInvariant(),
        v => Enum.Parse<GuardianshipStatus>(v, true));

/// <summary>
/// Stored as <c>confirm_email</c>, <c>reset_password</c>, <c>change_email</c>, <c>close_sessions</c>, <c>reactivate_account</c>,
/// <c>guardian_invite</c>, <c>ward_access</c>.
/// </summary>
internal sealed class EmailTokenPurposeConverter()
    : ValueConverter<EmailTokenPurpose, string>(
        v => v == EmailTokenPurpose.ConfirmEmail ? "confirm_email"
            : v == EmailTokenPurpose.ResetPassword ? "reset_password"
            : v == EmailTokenPurpose.CloseSessions ? "close_sessions"
            : v == EmailTokenPurpose.ReactivateAccount ? "reactivate_account"
            : v == EmailTokenPurpose.GuardianInvite ? "guardian_invite"
            : v == EmailTokenPurpose.WardAccess ? "ward_access"
            : "change_email",
        v => v == "confirm_email" ? EmailTokenPurpose.ConfirmEmail
            : v == "reset_password" ? EmailTokenPurpose.ResetPassword
            : v == "close_sessions" ? EmailTokenPurpose.CloseSessions
            : v == "reactivate_account" ? EmailTokenPurpose.ReactivateAccount
            : v == "guardian_invite" ? EmailTokenPurpose.GuardianInvite
            : v == "ward_access" ? EmailTokenPurpose.WardAccess
            : EmailTokenPurpose.ChangeEmail);
