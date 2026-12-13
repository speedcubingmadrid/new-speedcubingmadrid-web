namespace Ams.Membership.Contracts;

/// <summary>Identifier of the daily retention job; the host registers it with Hangfire.</summary>
public static class PrivacyJobs
{
    public const string RetentionJobId = "privacy-retention";

    /// <summary>Every day at 03:15 (Europe/Madrid).</summary>
    public const string RetentionCron = "15 3 * * *";
}

/// <param name="ExMembersErased">Ex-members anonymised (or that would be, in dry-run).</param>
/// <param name="InactiveWarned">Inactive accounts that received the warning notice.</param>
/// <param name="InactiveErased">Inactive accounts erased after the grace period.</param>
/// <param name="DeactivationWarned">Accounts a year without signing in that received the deactivation notice.</param>
/// <param name="Deactivated">Accounts deactivated 30 days after that notice.</param>
public sealed record RetentionRunResult(int ExMembersErased, int InactiveWarned, int InactiveErased, int DeactivationWarned = 0, int Deactivated = 0);

/// <summary>Entry point of the retention job of Membership (resolved by Hangfire from the DI container).</summary>
public interface IPrivacyJobs
{
    /// <summary>
    /// Runs the retention rules, each behind its own flag in <c>Privacy:Retention:*</c> (see <c>docs/technical/data-protection.md</c>):
    /// ex-members anonymised 5 years after their last period ended (on by default, confirmed by the board), accounts inactive for
    /// 2 years warned and then erased after a grace period (off by default, to confirm). Idempotent; counts only in the logs.
    /// </summary>
    Task<RetentionRunResult> RunRetentionAsync(CancellationToken cancellationToken = default);
}
