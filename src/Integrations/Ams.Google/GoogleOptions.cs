namespace Ams.Google;

/// <summary>Section <c>Google</c> (environment variables <c>Google__*</c>). See <c>docs/technical/admin-auth.md</c>.</summary>
public sealed class GoogleOptions
{
    public const string SectionName = "Google";

    /// <summary>Workspace domain: admin sign-in accepts only accounts of this domain (ID token <c>hd</c> claim and e-mail suffix).</summary>
    public string HostedDomain { get; set; } = "speedcubingmadrid.org";

    /// <summary>OAuth client of the admin sign-in (Google Cloud project, type "Web application"). Not secret.</summary>
    public string? ClientId { get; set; }

    /// <summary>Secret of that client. Server <c>.env</c> only.</summary>
    public string? ClientSecret { get; set; }

    /// <summary>JSON key of the service account with domain-wide delegation (inside the container, e.g. <c>/keys/google-service-account.json</c>).</summary>
    public string? ServiceAccountKeyPath { get; set; }

    /// <summary>Workspace user the service account impersonates for Directory calls (holds the custom "groups read" admin role).</summary>
    public string AdminSubject { get; set; } = "no-reply@speedcubingmadrid.org";

    /// <summary>Members of this group (direct or nested) get the <c>board</c> role in the panel.</summary>
    public string BoardGroup { get; set; } = "juntadirectiva@speedcubingmadrid.org";

    /// <summary>Members of this group (direct or nested) get the <c>content_editor</c> role in the panel.</summary>
    public string ContentEditorGroup { get; set; } = "editores-web@speedcubingmadrid.org";

    /// <summary>Production only: synchronise Google Groups from the web (not built yet).</summary>
    public bool SyncGroups { get; set; }

    /// <summary>Base URL of the Gmail API (tests point it to a fake).</summary>
    public string GmailBaseUrl { get; set; } = "https://gmail.googleapis.com";

    /// <summary>Base URL of the Admin SDK Directory API (tests point it to a fake).</summary>
    public string DirectoryBaseUrl { get; set; } = "https://admin.googleapis.com";

    /// <summary>True when the client and the service account key are configured: the panel then offers "Entrar con Google".</summary>
    public bool AdminLoginEnabled =>
        !string.IsNullOrWhiteSpace(ClientId)
        && !string.IsNullOrWhiteSpace(ClientSecret)
        && !string.IsNullOrWhiteSpace(ServiceAccountKeyPath);
}
