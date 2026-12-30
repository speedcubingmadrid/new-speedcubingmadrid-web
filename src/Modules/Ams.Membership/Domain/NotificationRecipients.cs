using Ams.Identity.Contracts;

namespace Ams.Membership.Domain;

/// <summary>Who receives a membership e-mail.</summary>
[Flags]
internal enum NotificationRecipients
{
    None = 0,
    Member = 1,
    Guardian = 2,
}

/// <summary>
/// Recipient rule of the membership e-mails (M3.9): minors get them at the guardian address; from 14 on, a person with
/// their own access also gets a copy. Uses <see cref="AgeRules"/> output (Madrid calendar), nothing is recomputed here.
/// </summary>
internal static class NotificationRecipientsRule
{
    public const int OwnCopyAge = 14;

    public static NotificationRecipients For(AccountAge age, bool hasOwnAccess)
    {
        ArgumentNullException.ThrowIfNull(age);
        if (!age.IsMinor)
        {
            return NotificationRecipients.Member;
        }

        return age.Age >= OwnCopyAge && hasOwnAccess
            ? NotificationRecipients.Guardian | NotificationRecipients.Member
            : NotificationRecipients.Guardian;
    }

    /// <summary>
    /// The addresses of a recipient set, trimmed, without duplicates (case-insensitive): for the guardian part every guardian
    /// with an account plus the guardian e-mail declared in the member data; for the member part the account's own e-mail.
    /// Shared by the membership e-mails and the members' Google Group.
    /// </summary>
    public static IReadOnlyList<string> Addresses(NotificationRecipients recipients, AccountMailInfo info, string? declaredGuardianEmail)
    {
        ArgumentNullException.ThrowIfNull(info);
        var to = new List<string>(4);
        void Add(string? address)
        {
            if (!string.IsNullOrWhiteSpace(address) && !to.Contains(address.Trim(), StringComparer.OrdinalIgnoreCase))
            {
                to.Add(address.Trim());
            }
        }

        if (recipients.HasFlag(NotificationRecipients.Guardian))
        {
            foreach (var guardian in info.GuardianEmails ?? [])
            {
                Add(guardian);
            }

            Add(declaredGuardianEmail);
        }

        if (recipients.HasFlag(NotificationRecipients.Member))
        {
            Add(info.Email);
        }

        return to;
    }
}
