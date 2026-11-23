using Ams.Membership.Infrastructure;
using Ams.Stripe;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Ams.Membership.Billing;

/// <summary>
/// Decides whether the Stripe customer of an (adult) member still carries the guardian's e-mail, i.e. payments are still in
/// the guardian's name. <see cref="Member.CustomerInGuardianName"/> is only a cheap pre-filter set at customer creation; the
/// answer comes from Stripe, and the flag is cleared as soon as the e-mail differs (or the guardian data is gone), so Stripe
/// is not asked again. A Stripe failure answers "no" (a notice is never worth an error) and keeps the flag.
/// </summary>
internal sealed partial class GuardianPayerCheck(MembershipDbContext db, IStripeGateway stripe, ILogger<GuardianPayerCheck> logger)
{
    public async Task<bool> StillInGuardianNameAsync(Member member, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(member);
        if (!member.CustomerInGuardianName || member.StripeCustomerId is null)
        {
            return false;
        }

        try
        {
            var customer = await stripe.GetCustomerAsync(member.StripeCustomerId, ct);
            var carries = customer?.Email is { Length: > 0 } customerEmail
                && member.GuardianEmail is { Length: > 0 } guardianEmail
                && string.Equals(customerEmail.Trim(), guardianEmail.Trim(), StringComparison.OrdinalIgnoreCase);
            if (!carries)
            {
                await db.Members.Where(m => m.AccountId == member.AccountId)
                    .ExecuteUpdateAsync(s => s.SetProperty(m => m.CustomerInGuardianName, false), ct);
            }

            return carries;
        }
        catch (Exception ex) when (ex is StripeGatewayException or StripeNotConfiguredException)
        {
            LogStripeFailure(ex, member.AccountId);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the Stripe customer of account {AccountId} to check the payer name")]
    private partial void LogStripeFailure(Exception exception, Guid accountId);
}
