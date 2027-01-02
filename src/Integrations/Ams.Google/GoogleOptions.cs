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

    /// <summary>The members' group in use by the association. Only a server with <c>App:Mode=Production</c> may change it.</summary>
    public const string ProductionMembersGroup = "notificaciones-socios@speedcubingmadrid.org";

    /// <summary>Synchronise the members' Google Group of this server's mode (<see cref="MembersGroupFor"/>) with the current members (phase 1). Off by default.</summary>
    public bool SyncGroups { get; set; }

    /// <summary>Members' group of a production server (<c>Google:MembersGroupProduction</c>).</summary>
    public string MembersGroupProduction { get; set; } = ProductionMembersGroup;

    /// <summary>Members' group of a staging or local server (<c>Google:MembersGroupStaging</c>), a test group.</summary>
    public string MembersGroupStaging { get; set; } = "socios-dev@speedcubingmadrid.org";

    /// <summary>
    /// The group the sync writes to: the production one only when <c>App:Mode=Production</c>, otherwise the staging one. So
    /// nothing changes at the cutover but <c>App__Mode</c>.
    /// </summary>
    public string MembersGroupFor(Ams.SharedKernel.Configuration.AppMode mode) =>
        (mode == Ams.SharedKernel.Configuration.AppMode.Production ? MembersGroupProduction : MembersGroupStaging).Trim().ToLowerInvariant();

    /// <summary>
    /// Drive folder (id, in a shared drive only the board can open) where "Guardar en Drive" creates the member and VAT
    /// sheets. Empty: the option is hidden. The id is not secret but stays out of the public repo (server <c>.env</c>).
    /// </summary>
    public string? ExportFolderId { get; set; }

    /// <summary>
    /// Drive folder "Galerías" (id, in the shared drive "Web AMS"): each gallery is one of its subfolders, read every night by
    /// <c>sync-galleries</c>. Empty: galleries cannot be created. Server <c>.env</c> only (public repo).
    /// </summary>
    public string? GalleriesFolderId { get; set; }

    /// <summary>True when galleries can read Drive (a folder is configured and the service account key is present).</summary>
    public bool GalleriesEnabled => !string.IsNullOrWhiteSpace(GalleriesFolderId) && !string.IsNullOrWhiteSpace(ServiceAccountKeyPath);

    /// <summary>Base URL of the Drive API (tests point it to a fake).</summary>
    public string DriveBaseUrl { get; set; } = "https://www.googleapis.com";

    /// <summary>True when sheets can be saved to Drive (a folder is configured and the service account key is present).</summary>
    public bool DriveExportEnabled => !string.IsNullOrWhiteSpace(ExportFolderId) && !string.IsNullOrWhiteSpace(ServiceAccountKeyPath);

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
