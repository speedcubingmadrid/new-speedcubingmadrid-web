namespace Ams.Messaging.Domain;

/// <summary>Section <c>Privacy:Retention:EmailLog</c>. 90 days confirmed by the board (2026-12-12): on by default.</summary>
internal sealed class EmailRetentionOptions
{
    public const string SectionName = "Privacy:Retention:EmailLog";

    public bool Enabled { get; set; } = true;

    public int Days { get; set; } = 90;

    /// <summary>Only log what would be blanked.</summary>
    public bool DryRun { get; set; }

    public int BatchSize { get; set; } = 500;
}
