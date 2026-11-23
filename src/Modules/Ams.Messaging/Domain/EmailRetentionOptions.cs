namespace Ams.Messaging.Domain;

/// <summary>Section <c>Privacy:Retention:EmailLog</c>. Off by default until the board confirms the period.</summary>
internal sealed class EmailRetentionOptions
{
    public const string SectionName = "Privacy:Retention:EmailLog";

    public bool Enabled { get; set; }

    public int Days { get; set; } = 90;

    /// <summary>Only log what would be blanked.</summary>
    public bool DryRun { get; set; }

    public int BatchSize { get; set; } = 500;
}
