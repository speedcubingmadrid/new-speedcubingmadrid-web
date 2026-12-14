using System.Globalization;
using System.Security.Claims;
using System.Text;
using Ams.Membership.Admin;
using Ams.Membership.Join;
using Ams.Membership.Status;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace Ams.Membership.Documents;

internal sealed record MemberDocumentItem(Guid Id, string Title, string Category, DateOnly Date, long Size, string ContentType);

internal sealed record MemberLinkItem(Guid Id, string Title, string Category, string Url);

internal sealed record MemberDocumentsResponse(IReadOnlyList<MemberDocumentItem> Items, IReadOnlyList<MemberLinkItem> Links);

internal sealed record AdminLinkItem(Guid Id, string Title, string Category, string Url, DateTimeOffset CreatedAt, string? CreatedBy);

internal sealed record AdminLinksResponse(IReadOnlyList<AdminLinkItem> Items);

internal sealed record LinkBody(string? Title, string? Category, string? Url);

internal sealed record AdminDocumentItem(
    Guid Id, string Title, string Category, DateOnly Date, string FileName, long Size, string ContentType, DateTimeOffset UploadedAt, string? UploadedBy);

internal sealed record AdminDocumentsResponse(IReadOnlyList<AdminDocumentItem> Items, long MaxBytes);

internal sealed record UpdateDocumentBody(string? Title, string? Category, DateOnly? Date);

/// <summary>
/// Members-only documents (accounts, assembly minutes, ...). Members read them through <c>/api/members/documents</c> (signed in and
/// member; the state comes from the same reader as <c>isMember</c>); the board manages them under <c>/api/admin/member-documents</c>
/// (CSRF, audited). Files live outside every public folder (<see cref="MemberDocumentsOptions.Path"/>); responses are
/// <c>private, no-store</c> and downloads are <c>attachment</c> with <c>nosniff</c>. Links to Google Drive folders or files (D-068) are
/// managed under <c>/api/admin/member-links</c> and returned to members with the documents.
/// </summary>
internal static class MemberDocumentEndpoints
{
    public const long MaxFileBytes = 20 * 1024 * 1024;

    private const long MaxRequestBytes = MaxFileBytes + 256 * 1024;
    private const int TitleMin = 3;
    private const int TitleMax = 150;
    private const int FieldMaxChars = 1000;
    private const int UrlMax = 500;
    private static readonly string[] LinkHosts = ["drive.google.com", "docs.google.com"];
    private static readonly DateOnly MinDate = new(1990, 1, 1);

    public static IServiceCollection AddMemberDocuments(IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<MemberDocumentsOptions>(configuration.GetSection(MemberDocumentsOptions.SectionName));
        services.AddSingleton<MemberDocumentStore>();
        return services;
    }

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var members = endpoints.MapGroup("/api/members/documents").RequireAuthorization().AddEndpointFilter(JoinEndpoints.NoStoreFilter);
        members.MapGet(string.Empty, ListForMembers);
        members.MapGet("/{id:guid}/file", Download);

        var admin = endpoints.MapGroup("/api/admin/member-documents")
            .RequireAuthorization(AdminAuth.PolicyBoard)
            .AddEndpointFilter(JoinEndpoints.NoStoreFilter);
        admin.ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden);
        // The response metadata feeds the OpenAPI document that the panel's types are generated from (D-059).
        admin.MapGet(string.Empty, ListForAdmin).Produces<AdminDocumentsResponse>();
        admin.MapPost(string.Empty, Upload)
            .Produces<AdminDocumentItem>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status413PayloadTooLarge);
        admin.MapPut("/{id:guid}", Update)
            .Produces<AdminDocumentItem>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        admin.MapDelete("/{id:guid}", Delete)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);

        var links = endpoints.MapGroup("/api/admin/member-links")
            .RequireAuthorization(AdminAuth.PolicyBoard)
            .AddEndpointFilter(JoinEndpoints.NoStoreFilter);
        links.ProducesProblem(StatusCodes.Status401Unauthorized).ProducesProblem(StatusCodes.Status403Forbidden);
        links.MapGet(string.Empty, ListLinksForAdmin).Produces<AdminLinksResponse>();
        links.MapPost(string.Empty, CreateLink)
            .Produces<AdminLinkItem>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest);
        links.MapPut("/{id:guid}", UpdateLink)
            .Produces<AdminLinkItem>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        links.MapDelete("/{id:guid}", DeleteLink)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);
        return endpoints;
    }

    private static IResult MembersOnly() => JoinEndpoints.Problem(403, "members_only", "Esta sección es solo para socios y socias.");

    private static IResult NotFound() => JoinEndpoints.Problem(404, "not_found", "No encontrado.");

    /// <summary>Null when the caller is a signed-in member, else the 401/403 answer.</summary>
    private static async Task<IResult?> RequireMemberAsync(ICurrentUser user, MembershipStateReader reader, CancellationToken ct)
    {
        if (SelfService.SelfServiceEndpoints.Subject(user) is not { } accountId)
        {
            return TypedResults.Unauthorized();
        }

        return (await reader.ReadAsync(accountId, ct)).IsMember ? null : MembersOnly();
    }

    // ---- members ----

    private static async Task<IResult> ListForMembers(ICurrentUser user, MembershipStateReader reader, MemberDocumentStore store, CancellationToken ct)
    {
        if (await RequireMemberAsync(user, reader, ct) is { } denied)
        {
            return denied;
        }

        var items = (await store.ListAsync(ct))
            .OrderByDescending(d => d.Date).ThenByDescending(d => d.UploadedAt)
            .Select(d => new MemberDocumentItem(d.Id, d.Title, d.Category, d.Date, d.Size, d.ContentType))
            .ToList();
        var links = (await store.ListLinksAsync(ct))
            .OrderBy(l => l.Title, StringComparer.Create(CultureInfo.GetCultureInfo("es-ES"), ignoreCase: true))
            .Select(l => new MemberLinkItem(l.Id, l.Title, l.Category, l.Url))
            .ToList();
        return TypedResults.Ok(new MemberDocumentsResponse(items, links));
    }

    private static async Task<IResult> Download(Guid id, ICurrentUser user, MembershipStateReader reader, MemberDocumentStore store, HttpContext http, CancellationToken ct)
    {
        if (await RequireMemberAsync(user, reader, ct) is { } denied)
        {
            return denied;
        }

        var document = await store.GetAsync(id, ct);
        var stream = document is null ? null : store.OpenRead(document);
        if (document is null || stream is null)
        {
            return NotFound();
        }

        http.Response.Headers.XContentTypeOptions = "nosniff";
        return TypedResults.File(stream, document.ContentType, document.FileName, enableRangeProcessing: false);
    }

    // ---- admin ----

    private static async Task<IResult> ListForAdmin(MemberDocumentStore store, CancellationToken ct)
    {
        var items = (await store.ListAsync(ct))
            .OrderByDescending(d => d.Date).ThenByDescending(d => d.UploadedAt)
            .Select(d => new AdminDocumentItem(d.Id, d.Title, d.Category, d.Date, d.FileName, d.Size, d.ContentType, d.UploadedAt, d.UploadedBy))
            .ToList();
        return TypedResults.Ok(new AdminDocumentsResponse(items, MaxFileBytes));
    }

    private static string? Validate(string? title, string? category, DateOnly? date, TimeProvider time)
    {
        if (title is null || title.Trim().Length is < TitleMin or > TitleMax)
        {
            return "title_invalid";
        }

        if (category is null || !MemberDocumentStore.Categories.Contains(category))
        {
            return "category_invalid";
        }

        var today = DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime);
        return date is not { } d || d < MinDate || d > today.AddYears(1) ? "date_invalid" : null;
    }

    private static IResult Invalid(string code) =>
        JoinEndpoints.Problem(400, code, code switch
        {
            "title_invalid" => "El título debe tener entre 3 y 150 caracteres.",
            "category_invalid" => "La categoría debe ser actas, cuentas u otros.",
            "date_invalid" => "La fecha no es válida.",
            "file_required" => "Falta el archivo.",
            "file_type_not_allowed" => "Solo se admiten PDF, Word, Excel, OpenDocument, PNG y JPG.",
            "url_invalid" => "El enlace debe ser una dirección https de Google Drive (drive.google.com o docs.google.com).",
            _ => "Petición no válida.",
        });

    private static async Task<IResult> Upload(
        HttpContext http,
        MemberDocumentStore store,
        IAuditLog audit,
        TimeProvider time,
        CancellationToken ct)
    {
        var request = http.Request;
        if (request.ContentLength > MaxRequestBytes)
        {
            return TooLarge();
        }

        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit)
        {
            limit.MaxRequestBodySize = MaxRequestBytes;
        }

        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType)
            || !contentType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || HeaderUtilities.RemoveQuotes(contentType.Boundary).Value is not { Length: > 0 and <= 200 } boundary)
        {
            return Invalid("invalid_request");
        }

        string? title = null;
        string? category = null;
        string? dateText = null;
        string? originalName = null;
        string? uploadPath = null;
        long size = 0;
        try
        {
            var reader = new MultipartReader(boundary, request.Body) { HeadersLengthLimit = 16 * 1024, BodyLengthLimit = MaxRequestBytes };
            while (await reader.ReadNextSectionAsync(ct) is { } section)
            {
                var disposition = ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var parsed) ? parsed : null;
                var name = disposition?.Name.Value?.Trim('"');
                if (disposition is null || name is null)
                {
                    continue;
                }

                if (name == "file" && uploadPath is null)
                {
                    originalName = disposition.FileName.Value?.Trim('"') ?? disposition.FileNameStar.Value;
                    uploadPath = store.NewUploadPath();
                    size = await CopyLimitedAsync(section.Body, uploadPath, ct);
                    if (size < 0)
                    {
                        TryDelete(uploadPath);
                        return TooLarge();
                    }
                }
                else if (name is "title" or "category" or "date")
                {
                    var text = await ReadTextAsync(section, ct);
                    switch (name)
                    {
                        case "title":
                            title = text;
                            break;
                        case "category":
                            category = text;
                            break;
                        default:
                            dateText = text;
                            break;
                    }
                }
            }
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            TryDelete(uploadPath);
            return TooLarge();
        }
        catch (InvalidDataException ex) when (ex.Message.Contains("limit", StringComparison.OrdinalIgnoreCase))
        {
            TryDelete(uploadPath);
            return TooLarge();
        }
        catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException or IOException)
        {
            TryDelete(uploadPath);
            return Invalid("invalid_request");
        }

        title = title?.Trim();
        category = category?.Trim().ToLowerInvariant();
        DateOnly? date = DateOnly.TryParseExact(dateText?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate) ? parsedDate : null;
        if (uploadPath is null || size == 0)
        {
            TryDelete(uploadPath);
            return Invalid("file_required");
        }

        if (Validate(title, category, date, time) is { } code)
        {
            TryDelete(uploadPath);
            return Invalid(code);
        }

        DetectedType? detected;
        await using (var check = new FileStream(uploadPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            detected = DocumentSniffer.Detect(check);
        }

        if (detected is null)
        {
            TryDelete(uploadPath);
            return Invalid("file_type_not_allowed");
        }

        var id = Guid.CreateVersion7();
        var admin = AdminMemberEndpoints.ActorOf(http.User);
        var document = new MemberDocument(
            id, title!, category!, date!.Value, SafeFileName(originalName, title!, detected.Extension), $"{id:N}.{detected.Extension}",
            size, detected.ContentType, time.GetUtcNow(), admin.Email);
        await store.AddAsync(document, uploadPath, ct);
        await audit.RecordAsync("member_document.uploaded", "member_document", id.ToString(), new { category, size, contentType = detected.ContentType }, ct);
        return TypedResults.Created($"/api/admin/member-documents/{id}", ToAdmin(document));
    }

    private static async Task<IResult> Update(Guid id, UpdateDocumentBody? body, MemberDocumentStore store, IAuditLog audit, TimeProvider time, CancellationToken ct)
    {
        var title = body?.Title?.Trim();
        var category = body?.Category?.Trim().ToLowerInvariant();
        if (Validate(title, category, body?.Date, time) is { } code)
        {
            return Invalid(code);
        }

        var updated = await store.UpdateAsync(id, title!, category!, body!.Date!.Value, ct);
        if (updated is null)
        {
            return NotFound();
        }

        await audit.RecordAsync("member_document.updated", "member_document", id.ToString(), new { category }, ct);
        return TypedResults.Ok(ToAdmin(updated));
    }

    private static async Task<IResult> Delete(Guid id, MemberDocumentStore store, IAuditLog audit, CancellationToken ct)
    {
        var removed = await store.DeleteAsync(id, ct);
        if (removed is null)
        {
            return NotFound();
        }

        await audit.RecordAsync("member_document.deleted", "member_document", id.ToString(), new { removed.Category, removed.Size }, ct);
        return TypedResults.NoContent();
    }

    // ---- links (Google Drive) ----

    private static async Task<IResult> ListLinksForAdmin(MemberDocumentStore store, CancellationToken ct)
    {
        var items = (await store.ListLinksAsync(ct))
            .OrderBy(l => l.Category, StringComparer.Ordinal).ThenBy(l => l.Title, StringComparer.Create(CultureInfo.GetCultureInfo("es-ES"), ignoreCase: true))
            .Select(ToAdmin)
            .ToList();
        return TypedResults.Ok(new AdminLinksResponse(items));
    }

    /// <summary>The trimmed URL when it is an absolute https address of Google Drive or Docs, without user info or a custom port; else null.</summary>
    internal static string? NormalizeLinkUrl(string? url)
    {
        var text = url?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > UrlMax
            || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !uri.IsDefaultPort
            || uri.UserInfo.Length > 0
            || !LinkHosts.Contains(uri.IdnHost, StringComparer.OrdinalIgnoreCase))
        {
            return null;
        }

        return uri.AbsoluteUri;
    }

    private static (string? Code, string Title, string Category, string Url) ValidateLink(LinkBody? body)
    {
        var title = body?.Title?.Trim() ?? string.Empty;
        var category = body?.Category?.Trim().ToLowerInvariant() ?? string.Empty;
        if (title.Length is < TitleMin or > TitleMax)
        {
            return ("title_invalid", title, category, string.Empty);
        }

        if (!MemberDocumentStore.Categories.Contains(category))
        {
            return ("category_invalid", title, category, string.Empty);
        }

        return NormalizeLinkUrl(body?.Url) is { } url ? (null, title, category, url) : ("url_invalid", title, category, string.Empty);
    }

    private static async Task<IResult> CreateLink(LinkBody? body, HttpContext http, MemberDocumentStore store, IAuditLog audit, TimeProvider time, CancellationToken ct)
    {
        var (code, title, category, url) = ValidateLink(body);
        if (code is not null)
        {
            return Invalid(code);
        }

        var link = new MemberLink(Guid.CreateVersion7(), title, category, url, time.GetUtcNow(), AdminMemberEndpoints.ActorOf(http.User).Email);
        await store.AddLinkAsync(link, ct);
        await audit.RecordAsync("member_link.created", "member_link", link.Id.ToString(), new { category }, ct);
        return TypedResults.Created($"/api/admin/member-links/{link.Id}", ToAdmin(link));
    }

    private static async Task<IResult> UpdateLink(Guid id, LinkBody? body, MemberDocumentStore store, IAuditLog audit, CancellationToken ct)
    {
        var (code, title, category, url) = ValidateLink(body);
        if (code is not null)
        {
            return Invalid(code);
        }

        var updated = await store.UpdateLinkAsync(id, title, category, url, ct);
        if (updated is null)
        {
            return NotFound();
        }

        await audit.RecordAsync("member_link.updated", "member_link", id.ToString(), new { category }, ct);
        return TypedResults.Ok(ToAdmin(updated));
    }

    private static async Task<IResult> DeleteLink(Guid id, MemberDocumentStore store, IAuditLog audit, CancellationToken ct)
    {
        var removed = await store.DeleteLinkAsync(id, ct);
        if (removed is null)
        {
            return NotFound();
        }

        await audit.RecordAsync("member_link.deleted", "member_link", id.ToString(), new { removed.Category }, ct);
        return TypedResults.NoContent();
    }

    private static AdminLinkItem ToAdmin(MemberLink l) => new(l.Id, l.Title, l.Category, l.Url, l.CreatedAt, l.CreatedBy);

    private static AdminDocumentItem ToAdmin(MemberDocument d) =>
        new(d.Id, d.Title, d.Category, d.Date, d.FileName, d.Size, d.ContentType, d.UploadedAt, d.UploadedBy);

    private static IResult TooLarge() => JoinEndpoints.Problem(413, "file_too_large", "El archivo supera los 20 MB.");

    // ---- upload helpers ----

    /// <summary>Copies the part to <paramref name="path"/> and stops as soon as it exceeds the limit (returns -1): nothing bigger is ever buffered or written.</summary>
    private static async Task<long> CopyLimitedAsync(Stream source, string path, CancellationToken ct)
    {
        await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, FileOptions.Asynchronous);
        var buffer = new byte[64 * 1024];
        long total = 0;
        int read;
        while ((read = await source.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > MaxFileBytes)
            {
                return -1;
            }

            await target.WriteAsync(buffer.AsMemory(0, read), ct);
        }

        return total;
    }

    private static async Task<string> ReadTextAsync(MultipartSection section, CancellationToken ct)
    {
        using var reader = new StreamReader(section.Body, Encoding.UTF8, false, 1024, leaveOpen: true);
        var buffer = new char[FieldMaxChars + 1];
        var read = await reader.ReadBlockAsync(buffer.AsMemory(), ct);
        return new string(buffer, 0, Math.Min(read, FieldMaxChars));
    }

    /// <summary>The download name: the original base name without path or control characters (or the title), with the extension the bytes proved.</summary>
    internal static string SafeFileName(string? original, string title, string extension)
    {
        var source = string.IsNullOrWhiteSpace(original) ? title : original;
        var name = Path.GetFileNameWithoutExtension(source.Replace('\\', '/').Split('/')[^1]);
        var cleaned = new StringBuilder();
        foreach (var c in name.Normalize(NormalizationForm.FormC))
        {
            cleaned.Append(char.IsLetterOrDigit(c) || c is ' ' or '-' or '_' or '.' or '(' or ')' ? c : '_');
        }

        var result = cleaned.ToString().Trim(' ', '.', '_');
        if (result.Length == 0)
        {
            result = "documento";
        }

        if (result.Length > 100)
        {
            result = result[..100].Trim();
        }

        return $"{result}.{extension}";
    }

    private static void TryDelete(string? path)
    {
        if (path is null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
