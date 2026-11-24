namespace Ams.SharedKernel.Configuration;

public enum AppMode
{
    Staging = 0,
    Production = 1,
}

/// <summary>Bound from the <c>App</c> section (<c>App__Mode</c>, ...).</summary>
public sealed class AppOptions
{
    public const string SectionName = "App";

    /// <summary>Defaults to the safest mode (Staging).</summary>
    public AppMode Mode { get; set; } = AppMode.Staging;

    /// <summary>Public origin of the website, used to build links in emails (<c>App:PublicBaseUrl</c>).</summary>
    public string PublicBaseUrl { get; set; } = "https://localhost";

    /// <summary>Git commit the image was built from; set by CI. Shown by <c>/api/system/info</c>.</summary>
    public string CommitSha { get; set; } = "unknown";
}
