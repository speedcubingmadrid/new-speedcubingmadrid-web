namespace Ams.Identity.Contracts;

/// <summary>Background jobs of the Identity module; the host registers them with Hangfire.</summary>
public interface IIdentityJobs
{
    /// <summary>
    /// Asks the WCA, for every account linked to a WCA account that has no WCA ID yet, whether the WCA has assigned one
    /// (results of a first competition published). Saves it, raises <see cref="WcaLinked"/> and mails the person.
    /// </summary>
    Task CheckWcaIdsAsync(CancellationToken cancellationToken);
}

/// <summary>Job identifiers of the Identity module.</summary>
public static class IdentityJobs
{
    public const string WcaIdCheckJobId = "wca-id-check";

    /// <summary>Every day at 01:30 (Europe/Madrid, after the 01:15 competitions sync).</summary>
    public const string WcaIdCheckCron = "30 1 * * *";
}
