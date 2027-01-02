using Ams.Membership.Contracts;
using Ams.SharedKernel.Auditing;
using Ams.SharedKernel.Results;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Ams.Content.Galleries;

/// <summary>
/// Galleries (phase 3, D-090). Members: <c>/api/members/galleries</c> (signed in and member now; photos of published galleries
/// only, never hidden ones). Panel: <c>/api/admin/galleries</c> (content editors and the board; CSRF; every change audited).
/// Photos are WebP files streamed from <see cref="GalleryOptions.Path"/>, never from a public folder.
/// </summary>
internal static class GalleryEndpoints
{
    private static readonly Dictionary<string, string> Titles = new(StringComparer.Ordinal)
    {
        ["gallery_not_found"] = "No existe esa galería.",
        ["photo_not_found"] = "No existe esa foto.",
        ["title_invalid"] = $"El título debe tener entre {GalleryService.TitleMin} y {GalleryService.TitleMax} caracteres.",
        ["date_invalid"] = "La fecha no es válida.",
        ["description_invalid"] = $"La descripción puede tener como mucho {GalleryService.DescriptionMax} caracteres.",
        ["galleries_not_configured"] = "Falta configurar la carpeta «Galerías» de Drive en el servidor.",
        ["drive_unavailable"] = "Google Drive no responde. Inténtalo de nuevo en un rato.",
        ["drive_folder_invalid"] = "Elige una carpeta de Drive de la forma «Galerías/año/galería».",
        ["drive_folder_in_use"] = "Esa carpeta ya es de otra galería.",
        ["photo_invalid"] = "Elige una foto visible de esta galería.",
        ["order_invalid"] = "El orden enviado no coincide con las fotos de la galería. Recarga la página.",
        ["date_not_in_year"] = "La fecha tiene que ser del año de la carpeta de Drive.",
    };

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var members = endpoints.MapGroup("/api/members/galleries").RequireAuthorization();
        members.MapGet("/", ListForMembers).AddEndpointFilter(NoStore).Produces<IReadOnlyList<MemberGalleryItem>>();
        members.MapGet("/{year:int}/{slug}", GetForMembers).AddEndpointFilter(NoStore).Produces<MemberGalleryDetail>().ProducesProblem(404);
        members.MapGet("/{year:int}/{slug}/photos/{photoId:guid}/{size}", PhotoForMembers).Produces(200, null, "image/webp").ProducesProblem(404);

        var admin = endpoints.MapGroup("/api/admin/galleries")
            .RequireAuthorization(AdminAuth.PolicyContentEditor)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        admin.MapGet("/", (GalleryService s, CancellationToken ct) => s.ListAsync(ct)).AddEndpointFilter(NoStore).Produces<GalleriesView>();
        admin.MapGet("/folders", Folders).AddEndpointFilter(NoStore).Produces<IReadOnlyList<DriveFolderItem>>().ProducesProblem(409);
        admin.MapPost("/", Create).AddEndpointFilter(NoStore).Produces<GalleryCreated>(201).ProducesProblem(400).ProducesProblem(409);
        admin.MapGet("/{id:guid}", Get).AddEndpointFilter(NoStore).Produces<GalleryDetail>().ProducesProblem(404);
        admin.MapPut("/{id:guid}", Update).AddEndpointFilter(NoStore).Produces(204).ProducesProblem(400).ProducesProblem(404);
        admin.MapDelete("/{id:guid}", Delete).AddEndpointFilter(NoStore).Produces(204).ProducesProblem(404);
        admin.MapPut("/{id:guid}/cover", Cover).AddEndpointFilter(NoStore).Produces(204).ProducesProblem(400).ProducesProblem(404);
        admin.MapPut("/{id:guid}/order", Order).AddEndpointFilter(NoStore).Produces(204).ProducesProblem(400).ProducesProblem(404);
        admin.MapPut("/{id:guid}/photos/{photoId:guid}", SetPhoto).AddEndpointFilter(NoStore).Produces(204).ProducesProblem(400).ProducesProblem(404);
        admin.MapGet("/{id:guid}/photos/{photoId:guid}/{size}", PhotoForAdmin).Produces(200, null, "image/webp").ProducesProblem(404);
        return endpoints;
    }

    // ---- members ----

    private static async Task<IResult> ListForMembers(ICurrentUser user, IMembershipApi membership, GalleryService s, CancellationToken ct) =>
        await RequireMemberAsync(user, membership, ct) ?? TypedResults.Ok(await s.ListPublishedAsync(ct));

    private static async Task<IResult> GetForMembers(int year, string slug, ICurrentUser user, IMembershipApi membership, GalleryService s, CancellationToken ct)
    {
        if (await RequireMemberAsync(user, membership, ct) is { } denied)
        {
            return denied;
        }

        return await s.GetPublishedAsync(year, slug, ct) is { } gallery ? TypedResults.Ok(gallery) : Problem(Error.NotFound("gallery_not_found", "No such gallery."));
    }

    private static async Task<IResult> PhotoForMembers(
        int year, string slug, Guid photoId, string size, ICurrentUser user, IMembershipApi membership, GalleryService s, HttpContext http, CancellationToken ct)
    {
        if (await RequireMemberAsync(user, membership, ct) is { } denied)
        {
            return denied;
        }

        return Photo(await s.OpenForMemberAsync(year, slug, photoId, SizeOf(size), ct), http);
    }

    private static async Task<IResult?> RequireMemberAsync(ICurrentUser user, IMembershipApi membership, CancellationToken ct)
    {
        var accountId = user.AccountId is { } real ? user.ActingAsId ?? real : (Guid?)null;
        if (accountId is not { } id)
        {
            return TypedResults.Unauthorized();
        }

        return await membership.IsMemberAsync(id, ct)
            ? null
            : TypedResults.Problem(
                title: "Las galerías son solo para socios.",
                statusCode: StatusCodes.Status403Forbidden,
                extensions: new Dictionary<string, object?> { ["code"] = "members_only" });
    }

    // ---- panel ----

    private static async Task<IResult> Folders(GalleryService s, CancellationToken ct)
    {
        var result = await s.FreeFoldersAsync(ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : Problem(result.Error);
    }

    private static async Task<IResult> Get(Guid id, GalleryService s, CancellationToken ct)
    {
        var result = await s.GetAsync(id, ct);
        return result.IsSuccess ? TypedResults.Ok(result.Value) : Problem(result.Error);
    }

    private static async Task<IResult> Create(CreateGalleryBody body, GalleryService s, IAuditLog audit, CancellationToken ct)
    {
        var result = await s.CreateAsync(body, ct);
        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        await audit.RecordAsync("content.gallery_created", "content_gallery", result.Value.Id.ToString(), new { result.Value.Year, result.Value.Slug }, ct);
        return TypedResults.Created($"/api/admin/galleries/{result.Value.Id}", result.Value);
    }

    private static async Task<IResult> Update(Guid id, UpdateGalleryBody body, GalleryService s, IAuditLog audit, CancellationToken ct)
    {
        var result = await s.UpdateAsync(id, body, ct);
        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        await audit.RecordAsync("content.gallery_updated", "content_gallery", id.ToString(), new { published = result.Value }, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Delete(Guid id, GalleryService s, IAuditLog audit, CancellationToken ct)
    {
        if (!await s.DeleteAsync(id, ct))
        {
            return Problem(Error.NotFound("gallery_not_found", "No such gallery."));
        }

        await audit.RecordAsync("content.gallery_deleted", "content_gallery", id.ToString(), null, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Cover(Guid id, CoverBody body, GalleryService s, IAuditLog audit, CancellationToken ct)
    {
        var result = await s.SetCoverAsync(id, body.PhotoId, ct);
        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        await audit.RecordAsync("content.gallery_cover_set", "content_gallery", id.ToString(), new { body.PhotoId }, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Order(Guid id, PhotoOrderBody body, GalleryService s, IAuditLog audit, CancellationToken ct)
    {
        var result = await s.ReorderAsync(id, body.PhotoIds, ct);
        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        await audit.RecordAsync("content.gallery_reordered", "content_gallery", id.ToString(), null, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> SetPhoto(Guid id, Guid photoId, PhotoBody body, GalleryService s, IAuditLog audit, CancellationToken ct)
    {
        if (body.Hidden is not { } hidden)
        {
            return Problem(Error.Validation("photo_invalid", "Send hidden."));
        }

        var result = await s.SetHiddenAsync(id, photoId, hidden, ct);
        if (result.IsFailure)
        {
            return Problem(result.Error);
        }

        await audit.RecordAsync(hidden ? "content.gallery_photo_hidden" : "content.gallery_photo_shown", "content_gallery_photo", photoId.ToString(), new { galleryId = id }, ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> PhotoForAdmin(Guid id, Guid photoId, string size, GalleryService s, HttpContext http, CancellationToken ct) =>
        Photo(await s.OpenForAdminAsync(id, photoId, SizeOf(size), ct), http);

    // ---- helpers ----

    /// <summary>Sizes in URLs: <c>s</c> (400 px) and <c>l</c> (1600 px); anything else is the small one.</summary>
    private static string SizeOf(string size) => size == GalleryStore.Large ? GalleryStore.Large : GalleryStore.Small;

    private static IResult Photo(FileStream? stream, HttpContext http)
    {
        if (stream is null)
        {
            return Problem(Error.NotFound("photo_not_found", "No such photo."));
        }

        // The URL carries ?v=<md5 prefix>, so a browser may keep a photo for a week; private: never in a shared cache.
        http.Response.Headers.CacheControl = "private, max-age=604800";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        return TypedResults.File(stream, "image/webp", enableRangeProcessing: false);
    }

    private static ValueTask<object?> NoStore(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "private, no-store";
        return next(context);
    }

    private static Microsoft.AspNetCore.Http.HttpResults.ProblemHttpResult Problem(Error error) =>
        TypedResults.Problem(
            title: Titles.GetValueOrDefault(error.Code, error.Message),
            statusCode: error.Type switch
            {
                ErrorType.NotFound => StatusCodes.Status404NotFound,
                ErrorType.Conflict => StatusCodes.Status409Conflict,
                _ => StatusCodes.Status400BadRequest,
            },
            extensions: new Dictionary<string, object?> { ["code"] = error.Code });
}
