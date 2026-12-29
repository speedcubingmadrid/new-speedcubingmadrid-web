using Ams.Identity.Contracts;
using Ams.Identity.Guardians;

namespace Ams.Identity.Auth;

/// <summary>The <see cref="IIdentityJobs"/> Hangfire calls: each job lives in its own service.</summary>
internal sealed class IdentityJobsRunner(WcaIdCheckJob wcaIds, GuardianshipService guardians) : IIdentityJobs
{
    public Task CheckWcaIdsAsync(CancellationToken cancellationToken) => wcaIds.CheckWcaIdsAsync(cancellationToken);

    public Task<int> NotifyAdultWardsAsync(CancellationToken cancellationToken) => guardians.NotifyAdultWardsAsync(cancellationToken);
}
