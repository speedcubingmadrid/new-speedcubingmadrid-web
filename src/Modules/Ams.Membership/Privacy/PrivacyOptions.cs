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

/// <summary>Accounts that never became members (or never signed in) for N years: warned, then erased after the grace period. To be confirmed by the board: off by default.</summary>
internal sealed class InactiveRetention
{
    public bool Enabled { get; set; }

    public int Years { get; set; } = 2;

    public int GraceDays { get; set; } = 30;

    public bool DryRun { get; set; }

    public int MaxPerRun { get; set; } = 100;
}
