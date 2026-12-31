using Ams.Identity.Contracts;

namespace Ams.League.Application;

/// <summary>Who gets a league e-mail about an account: the member when they have their own access, and every guardian.</summary>
internal static class LeagueMail
{
    public static async Task<(string? FirstName, IReadOnlyList<string> To)?> RecipientsAsync(IIdentityApi identity, Guid accountId, CancellationToken ct)
    {
        if (await identity.GetMailInfoAsync(accountId, ct) is not { } info)
        {
            return null;
        }

        var to = new List<string>();
        foreach (var address in (info.HasOwnAccess ? new[] { info.Email } : []).Concat(info.GuardianEmails ?? []))
        {
            if (!string.IsNullOrWhiteSpace(address) && !to.Contains(address.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                to.Add(address.Trim());
            }
        }

        return to.Count == 0 ? null : (info.FirstName, to);
    }
}
