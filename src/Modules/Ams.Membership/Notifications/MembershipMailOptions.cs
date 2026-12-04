namespace Ams.Membership.Notifications;

/// <summary>Configuration section <c>Membership</c> (mail part).</summary>
internal sealed class MembershipMailOptions
{
    public const string SectionName = "Membership";

    /// <summary>Address that receives the board's daily summary (<c>Membership:BoardEmail</c>). Empty: the summary is skipped (and logged).</summary>
    public string BoardEmail { get; set; } = string.Empty;
}
