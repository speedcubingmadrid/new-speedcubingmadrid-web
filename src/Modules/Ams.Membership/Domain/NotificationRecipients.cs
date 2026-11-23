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
}
