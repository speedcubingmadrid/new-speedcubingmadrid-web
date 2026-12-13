namespace Ams.Membership.Privacy;

/// <summary>Section <c>Privacy</c> (env <c>Privacy__Retention__ExMembers__Enabled</c>, ...). Defaults follow D-055.</summary>
internal sealed class PrivacyOptions
{
    public const string SectionName = "Privacy";

    public RetentionOptions Retention { get; set; } = new();

    /// <summary>Exports of "Mis datos" per account per hour.</summary>
    public int ExportPerHour { get; set; } = 5;
}

internal sealed class RetentionOptions
{
    public ExMemberRetention ExMembers { get; set; } = new();

    public InactiveRetention InactiveAccounts { get; set; } = new();
}

/// <summary>Ex-members: anonymised N years after their last period ended. The 5 years are confirmed by the board, so this is on by default.</summary>
internal sealed class ExMemberRetention
{
    public bool Enabled { get; set; } = true;

    public int Years { get; set; } = 5;

    /// <summary>
    /// Only log how many would be anonymised. Defaults to true (lead decision D-055): anonymisation is irreversible and migrated
    /// WordPress members may match at once, so the board reviews a dry run before setting <c>Privacy__Retention__ExMembers__DryRun=false</c>.
    /// </summary>
    public bool DryRun { get; set; } = true;

    /// <summary>Safety cap per run.</summary>
    public int MaxPerRun { get; set; } = 100;
}

/// <summary>
/// Accounts that never became members (or never signed in) for N years: warned, then erased after the grace period. 2 years
/// and 30 days confirmed by the board (2026-12-12), so this is on by default.
/// </summary>
internal sealed class InactiveRetention
{
    public bool Enabled { get; set; } = true;

    public int Years { get; set; } = 2;

    public int GraceDays { get; set; } = 30;

    /// <summary>A year without signing in: warned, then deactivated <see cref="DeactivateGraceDays"/> later (board decision 2026-12-12).</summary>
    public int DeactivateAfterYears { get; set; } = 1;

    public int DeactivateGraceDays { get; set; } = 30;

    /// <summary>
    /// Only log how many would be warned or erased. Defaults to true like the ex-member rule: the erasure is irreversible, so the
    /// board reviews the first counts on production before setting <c>Privacy__Retention__InactiveAccounts__DryRun=false</c>.
    /// </summary>
    public bool DryRun { get; set; } = true;

    public int MaxPerRun { get; set; } = 100;
}
