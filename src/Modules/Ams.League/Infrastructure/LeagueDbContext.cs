using Microsoft.EntityFrameworkCore;

namespace Ams.League.Infrastructure;

internal sealed class LeagueDbContext(DbContextOptions<LeagueDbContext> options) : DbContext(options)
{
    public const string Schema = "league";

    public DbSet<Season> Seasons => Set<Season>();

    public DbSet<SeasonCompetition> SeasonCompetitions => Set<SeasonCompetition>();

    public DbSet<RemovedCompetition> RemovedCompetitions => Set<RemovedCompetition>();

    public DbSet<Participant> Participants => Set<Participant>();

    public DbSet<SorAmsSnapshot> SorAmsSnapshots => Set<SorAmsSnapshot>();

    public DbSet<MaxRankingsSnapshot> MaxRankingsSnapshots => Set<MaxRankingsSnapshot>();

    public DbSet<CompetitionResultRow> CompetitionResults => Set<CompetitionResultRow>();

    public DbSet<StandingRow> Standings => Set<StandingRow>();

    public DbSet<ManualAdjustment> ManualAdjustments => Set<ManualAdjustment>();

    public DbSet<OptOut> OptOuts => Set<OptOut>();

    public DbSet<PersonRanksCache> PersonRanks => Set<PersonRanksCache>();

    public DbSet<LeagueJob> Jobs => Set<LeagueJob>();

    public DbSet<FamilyRequest> FamilyRequests => Set<FamilyRequest>();

    public DbSet<WcaReminder> WcaReminders => Set<WcaReminder>();

    public DbSet<CompetitionReminder> CompetitionReminders => Set<CompetitionReminder>();

    public DbSet<WcaMatch> WcaMatches => Set<WcaMatch>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);

        modelBuilder.Entity<Season>(b =>
        {
            b.ToTable("seasons", t =>
            {
                t.HasCheckConstraint("ck_seasons_status", "status IN ('draft','running','closing','closed')");
                t.HasCheckConstraint("ck_seasons_dates", "ends_on >= starts_on");
            });
            b.HasKey(s => s.Id);
            b.Property(s => s.Code).HasMaxLength(32).IsRequired();
            b.HasIndex(s => s.Code).IsUnique().HasDatabaseName("ux_seasons_code");
            b.Property(s => s.Name).HasMaxLength(120).IsRequired();
            b.Property(s => s.Status).HasMaxLength(16).IsRequired();
            b.Property(s => s.Events).HasColumnType("text[]");
            b.Property(s => s.FamilyEvents).HasColumnType("text[]");
            b.Property(s => s.Version).HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
        });

        modelBuilder.Entity<SeasonCompetition>(b =>
        {
            b.ToTable("season_competitions", t => t.HasCheckConstraint("ck_season_competitions_category", "category BETWEEN 1 AND 3"));
            b.HasKey(c => new { c.SeasonId, c.CompetitionId });
            b.Property(c => c.CompetitionId).HasColumnName("competition_wca_id").HasMaxLength(64);
            b.Property(c => c.Name).HasMaxLength(200).IsRequired();
            b.Property(c => c.RescorePending).HasDefaultValue(false);
            b.HasOne<Season>().WithMany().HasForeignKey(c => c.SeasonId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<WcaReminder>(b =>
        {
            b.ToTable("wca_reminders");
            b.HasKey(r => r.Id);
            b.Property(r => r.CompetitionId).HasColumnName("competition_wca_id").HasMaxLength(64);
            b.HasIndex(r => r.AccountId).HasDatabaseName("ix_wca_reminders_account");
        });

        modelBuilder.Entity<CompetitionReminder>(b =>
        {
            b.ToTable("competition_reminders");
            b.HasKey(r => r.CompetitionId);
            b.Property(r => r.CompetitionId).HasColumnName("competition_wca_id").HasMaxLength(64);
        });

        modelBuilder.Entity<WcaMatch>(b =>
        {
            b.ToTable("wca_matches", t => t.HasCheckConstraint("ck_wca_matches_status", "status IN ('pending','dismissed')"));
            b.HasKey(m => m.Id);
            b.Property(m => m.WcaId).HasMaxLength(10).IsRequired();
            b.Property(m => m.WcaName).HasMaxLength(200).IsRequired();
            b.Property(m => m.CompetitionId).HasColumnName("competition_wca_id").HasMaxLength(64).IsRequired();
            b.Property(m => m.Status).HasMaxLength(16).IsRequired();
            b.HasIndex(m => new { m.AccountId, m.WcaId }).IsUnique().HasDatabaseName("ux_wca_matches_account_wca");
        });

        modelBuilder.Entity<RemovedCompetition>(b =>
        {
            b.ToTable("removed_competitions");
            b.HasKey(c => new { c.SeasonId, c.CompetitionId });
            b.Property(c => c.CompetitionId).HasColumnName("competition_wca_id").HasMaxLength(64);
            b.HasOne<Season>().WithMany().HasForeignKey(c => c.SeasonId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<Participant>(b =>
        {
            b.ToTable("participants", t => t.HasCheckConstraint("ck_participants_track", "track IN ('standard','family')"));
            b.HasKey(p => new { p.SeasonId, p.AccountId });
            b.Property(p => p.WcaId).HasMaxLength(10).IsRequired();
            b.HasIndex(p => new { p.SeasonId, p.WcaId }).IsUnique().HasDatabaseName("ux_participants_season_wca");
            b.HasIndex(p => p.AccountId).HasDatabaseName("ix_participants_account");
            b.Property(p => p.Name).HasMaxLength(200).IsRequired();
            b.Property(p => p.Track).HasMaxLength(16).IsRequired();
            b.Property(p => p.JoinedAs).HasMaxLength(24).IsRequired();
            b.HasOne<Season>().WithMany().HasForeignKey(p => p.SeasonId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SorAmsSnapshot>(b =>
        {
            b.ToTable("sor_ams_snapshots");
            b.HasKey(s => s.Id);
            b.Property(s => s.WcaId).HasMaxLength(10).IsRequired();
            b.Property(s => s.Track).HasMaxLength(16).IsRequired();
            b.Property(s => s.Kind).HasMaxLength(24).IsRequired();
            b.Property(s => s.Ranks).HasColumnType("jsonb").IsRequired();
            b.HasIndex(s => new { s.SeasonId, s.AccountId, s.Kind }).HasDatabaseName("ix_sor_ams_snapshots_season_account");
            b.HasOne<Season>().WithMany().HasForeignKey(s => s.SeasonId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<MaxRankingsSnapshot>(b =>
        {
            b.ToTable("max_rankings_snapshots");
            b.HasKey(s => s.Id);
            b.Property(s => s.Track).HasMaxLength(16).IsRequired();
            b.Property(s => s.Kind).HasMaxLength(24).IsRequired();
            b.Property(s => s.Ranks).HasColumnType("jsonb").IsRequired();
            b.HasIndex(s => new { s.SeasonId, s.Track, s.Kind }).HasDatabaseName("ix_max_rankings_snapshots_season");
            b.HasOne<Season>().WithMany().HasForeignKey(s => s.SeasonId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<CompetitionResultRow>(b =>
        {
            b.ToTable("competition_results");
            b.HasKey(r => new { r.SeasonId, r.CompetitionId, r.AccountId });
            b.Property(r => r.CompetitionId).HasColumnName("competition_wca_id").HasMaxLength(64);
            b.Property(r => r.WcaId).HasMaxLength(10).IsRequired();
            b.Property(r => r.Track).HasMaxLength(16).IsRequired();
            b.HasIndex(r => new { r.SeasonId, r.AccountId }).HasDatabaseName("ix_competition_results_account");
            b.HasOne<SeasonCompetition>().WithMany().HasForeignKey(r => new { r.SeasonId, r.CompetitionId }).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<StandingRow>(b =>
        {
            b.ToTable("standings", t => t.HasCheckConstraint("ck_standings_movement", "movement IN ('up','down','stay')"));
            b.HasKey(s => new { s.SeasonId, s.AccountId });
            b.Property(s => s.WcaId).HasMaxLength(10).IsRequired();
            b.Property(s => s.Track).HasMaxLength(16).IsRequired();
            b.Property(s => s.Movement).HasMaxLength(8).IsRequired();
            b.HasOne<Season>().WithMany().HasForeignKey(s => s.SeasonId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ManualAdjustment>(b =>
        {
            b.ToTable("manual_adjustments", t => t.HasCheckConstraint("ck_manual_adjustments_reason", "length(reason) BETWEEN 3 AND 500"));
            b.HasKey(a => a.Id);
            b.Property(a => a.Reason).HasMaxLength(500).IsRequired();
            b.HasIndex(a => new { a.SeasonId, a.AccountId }).HasDatabaseName("ix_manual_adjustments_season_account");
            b.HasOne<Season>().WithMany().HasForeignKey(a => a.SeasonId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<OptOut>(b =>
        {
            b.ToTable("opt_outs");
            b.HasKey(o => o.AccountId);
        });

        modelBuilder.Entity<LeagueJob>(b =>
        {
            b.ToTable("jobs", t => t.HasCheckConstraint("ck_jobs_status", "status IN ('queued','running','succeeded','failed')"));
            b.HasKey(j => j.Id);
            b.Property(j => j.Kind).HasMaxLength(32).IsRequired();
            b.Property(j => j.CompetitionId).HasMaxLength(64);
            b.Property(j => j.Status).HasMaxLength(16).IsRequired();
            b.Property(j => j.ErrorCode).HasMaxLength(64);
            b.Property(j => j.Summary).HasColumnType("jsonb");
            b.HasIndex(j => new { j.SeasonId, j.CreatedAt }).HasDatabaseName("ix_jobs_season");
            b.HasOne<Season>().WithMany().HasForeignKey(j => j.SeasonId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<PersonRanksCache>(b =>
        {
            b.ToTable("person_ranks");
            b.HasKey(p => p.WcaId);
            b.Property(p => p.WcaId).HasMaxLength(10);
            b.Property(p => p.Name).HasMaxLength(200).IsRequired();
            b.Property(p => p.Ranks).HasColumnType("jsonb").IsRequired();
            b.Property(p => p.Records).HasColumnType("jsonb").HasDefaultValueSql("'{}'::jsonb").IsRequired();
        });

        modelBuilder.Entity<FamilyRequest>(b =>
        {
            b.ToTable("family_requests", t =>
            {
                t.HasCheckConstraint("ck_family_requests_kind", "kind IN ('join','leave')");
                t.HasCheckConstraint("ck_family_requests_status", "status IN ('pending','approved','rejected','cancelled')");
                t.HasCheckConstraint("ck_family_requests_approved", "status <> 'approved' OR effective_season_id IS NOT NULL");
            });
            b.HasKey(r => r.Id);
            b.Property(r => r.Kind).HasMaxLength(8).IsRequired();
            b.Property(r => r.Status).HasMaxLength(16).IsRequired();
            b.Property(r => r.Comment).HasMaxLength(500);
            b.Property(r => r.Reason).HasMaxLength(500);
            b.HasIndex(r => r.AccountId, "ix_family_requests_account").HasDatabaseName("ix_family_requests_account");
            b.HasIndex(r => r.AccountId, "ux_family_requests_pending").HasDatabaseName("ux_family_requests_pending").IsUnique().HasFilter("status = 'pending'");
            b.HasIndex(r => new { r.Status, r.CreatedAt }).HasDatabaseName("ix_family_requests_status");
            b.HasOne<Season>().WithMany().HasForeignKey(r => r.EffectiveSeasonId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
