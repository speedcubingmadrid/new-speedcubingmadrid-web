namespace Ams.Wca;

/// <summary>Configuration bound from the <c>Wca</c> section (env var form: <c>Wca__BaseUrl</c>).</summary>
public sealed class WcaOptions
{
    public const string SectionName = "Wca";
    public const string DefaultBaseUrl = "https://www.worldcubeassociation.org/api/v0/";
    public const string DefaultUserAgent = "AMS-Web (contacto@speedcubingmadrid.org)";

    /// <summary>Base URL of the WCA API (a trailing slash is added when missing).</summary>
    public string BaseUrl { get; set; } = DefaultBaseUrl;

    public string UserAgent { get; set; } = DefaultUserAgent;

    /// <summary>
    /// Keywords that mark a competition as "Madrid" (Q-010). Null or empty means <c>["Madrid"]</c>.
    /// Env var form: <c>Wca__MadridKeywords__0</c>, <c>Wca__MadridKeywords__1</c>, ...
    /// </summary>
    public string[]? MadridKeywords { get; set; }

    /// <summary>Minimum spacing between two requests, shared by the whole app.</summary>
    public TimeSpan MinRequestInterval { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>Total time allowed for one logical request, including retries.</summary>
    public TimeSpan TotalTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Time allowed for a single attempt.</summary>
    public TimeSpan AttemptTimeout { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Delay before each retry (one entry per retry). Null or empty means 2 s, then 5 s. Kept null by default
    /// because the configuration binder appends to non-empty default arrays instead of replacing them.
    /// </summary>
    public TimeSpan[]? RetryDelays { get; set; }

    internal TimeSpan[] EffectiveRetryDelays =>
        RetryDelays is { Length: > 0 } d ? d : [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    /// <summary>Upper bound for a server-provided <c>Retry-After</c>.</summary>
    public TimeSpan MaxRetryAfter { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Safety valve for pagination.</summary>
    public int MaxPages { get; set; } = 100;
}
