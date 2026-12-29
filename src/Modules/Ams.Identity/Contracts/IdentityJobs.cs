namespace Ams.Identity.Contracts;

/// <summary>Background jobs of the Identity module; the host registers them with Hangfire.</summary>
public interface IIdentityJobs
{
    /// <summary>
    /// Asks the WCA, for every account linked to a WCA account that has no WCA ID yet, whether the WCA has assigned one
    /// (results of a first competition published). Saves it, raises <see cref="WcaLinked"/> and mails the person.
    /// </summary>
    Task CheckWcaIdsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Guardianships (phase 1b): tells every ward that turned 18 in the last days, and its guardians, that the guardianships
    /// can end now (and asks for own access when the account has none). Returns how many accounts were notified.
    /// </summary>
    Task<int> NotifyAdultWardsAsync(CancellationToken cancellationToken);
}

/// <summary>Job identifiers of the Identity module.</summary>
public static class IdentityJobs
{
    public const string WcaIdCheckJobId = "wca-id-check";

    /// <summary>Every day at 01:30 (Europe/Madrid, after the 01:15 competitions sync).</summary>
    public const string WcaIdCheckCron = "30 1 * * *";

    public const string WardAdultJobId = "ward-adult-notice";

    /// <summary>Every day at 09:00 (Europe/Madrid): the notice reaches people during the day of the birthday.</summary>
    public const string WardAdultCron = "0 9 * * *";
}
