using Ams.Identity.Domain;
using Ams.Identity.Infrastructure;
using Ams.SharedKernel.Configuration;
using Ams.Wca;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Ams.Identity.Auth;

/// <summary>WCA state of the child a guardian acts on, for "Mi cuenta → Hijos y tutores".</summary>
/// <param name="CanLink">Not linked and the child has no own access (a child with own access links the WCA itself).</param>
internal sealed record WcaWardStatusResponse(bool Enabled, bool Linked, string? WcaId, string? WcaName, bool CanLink);

/// <summary>
/// A guardian links the WCA account of a child (spec "En la cuenta de un hijo, el tutor puede vincular la WCA en su nombre";
/// <c>docs/technical/guardianships.md</c>). Only while acting on the child, and only for a child without own access: the link
/// keeps the WCA ID and WCA user on the child's account; the child gets no sign-in from it until it has own access. Same
/// two steps as the own link (the WCA account comes back pending, the guardian confirms it), the guardian's password first.
/// The guardianships do not change.
/// </summary>
internal static class WcaWardEndpoints
{
    public const string WardPage = "/cuenta?tab=hijos";

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var ward = endpoints.MapGroup("/api/me/ward-wca")
            .RequireAuthorization()
            .AddEndpointFilter(WcaEndpoints.NoStoreFilter)
            .AddEndpointFilter(RequireActing);
        ward.MapGet("", GetStatusAsync).Produces<WcaWardStatusResponse>();
        ward.MapPost("/link", LinkAsync).RequireRateLimiting(AuthConstants.PolicyAuthAccount)
            .Produces<WcaRedirectResponse>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status409Conflict);
        ward.MapGet("/link/pending", GetPendingLink).Produces<WcaPendingLinkResponse>().ProducesProblem(StatusCodes.Status404NotFound);
        ward.MapPost("/link/confirm", ConfirmLinkAsync).RequireRateLimiting(AuthConstants.PolicyAuthAccount)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        ward.MapDelete("/link/pending", CancelPendingLink).Produces(StatusCodes.Status204NoContent);
    }

    /// <summary>These routes are about the child a guardian acts on: 409 <c>not_acting</c> on the own account.</summary>
    private static async ValueTask<object?> RequireActing(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        if (Caller.TryGet(context.HttpContext.User, out var caller) && caller.ActingAs is null)
        {
            return AuthEndpoints.Problem(409, WcaErrors.NotActing, "Entra en la cuenta de tu hijo para hacer esto.");
        }

        return await next(context);
    }

    private static async Task<IResult> GetStatusAsync(HttpContext http, IdentityDbContext db, IOptions<WcaOAuthOptions> options, CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller) || caller.ActingAs is not { } wardId)
        {
            return TypedResults.Unauthorized();
        }

        var account = await db.Accounts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == wardId && a.DeletedAt == null, ct);
        if (account is null)
        {
            return TypedResults.Unauthorized();
        }

        var linked = await db.ExternalLogins.AnyAsync(e => e.AccountId == wardId && e.Provider == WcaAccountService.Provider, ct);
        var ownAccess = await db.Credentials.AnyAsync(c => c.AccountId == wardId, ct);
        return TypedResults.Ok(new WcaWardStatusResponse(
            options.Value.Enabled,
            linked,
            account.WcaId,
            linked ? account.WcaName : null,
            options.Value.Enabled && !linked && !ownAccess));
    }

    /// <summary>
    /// <c>POST /api/me/ward-wca/link {password}</c>: the guardian's own password, then the WCA URL to open. 409
    /// <c>has_own_access</c> when the child can link it itself, <c>wca_already_linked</c> when it is linked.
    /// </summary>
    private static async Task<IResult> LinkAsync(
        WcaLinkBody body,
        HttpContext http,
        IdentityDbContext db,
        CredentialService credentials,
        IWcaOAuthClient oauth,
        IOptions<WcaOAuthOptions> options,
        IOptions<AppOptions> app,
        WcaCookies cookies,
        CancellationToken ct)
    {
        if (!options.Value.Enabled)
        {
            return TypedResults.NotFound();
        }

        if (!Caller.TryGet(http.User, out var caller) || caller.ActingAs is not { } wardId)
        {
            return TypedResults.Unauthorized();
        }

        if (await db.Credentials.AnyAsync(c => c.AccountId == wardId, ct))
        {
            return AuthEndpoints.Problem(409, WcaErrors.WardHasOwnAccess, "Tu hijo tiene acceso propio: puede vincular la WCA desde su cuenta.");
        }

        if (await db.ExternalLogins.AnyAsync(e => e.AccountId == wardId && e.Provider == WcaAccountService.Provider, ct))
        {
            return AuthEndpoints.Problem(409, WcaErrors.AlreadyLinked, "Esta cuenta ya está vinculada a la WCA.");
        }

        // The guardian proves it is still at the keyboard with its own password (a WCA-only guardian has none: refused).
        var credential = await db.Credentials.FirstOrDefaultAsync(c => c.Id == caller.CredentialId, ct);
        if (credential is null)
        {
            return TypedResults.Unauthorized();
        }

        if (body is null || string.IsNullOrEmpty(body.Password) || body.Password.Length > IdentityRules.PasswordMaxLength
            || !await credentials.CheckPasswordAsync(credential, body.Password))
        {
            if (credential.PasswordHash is not null)
            {
                await credentials.RegisterFailureAsync(credential);
            }

            return AuthEndpoints.Problem(400, "invalid_password", "La contraseña no es correcta.");
        }

        var pkce = WcaPkce.Create();
        var flow = cookies.StartFlow(http, WcaFlowMode.LinkWard, pkce.Verifier, WardPage, wardId, credential.SecurityStamp);
        return TypedResults.Ok(new WcaRedirectResponse(oauth.BuildAuthorizeUrl(WcaEndpoints.RedirectUri(app), flow.State, pkce.Challenge)));
    }

    private static IResult GetPendingLink(HttpContext http, WcaCookies cookies)
    {
        if (!Caller.TryGet(http.User, out var caller) || caller.ActingAs is not { } wardId)
        {
            return TypedResults.Unauthorized();
        }

        return cookies.ReadPendingLink(http, wardId) is { } link
            ? TypedResults.Ok(new WcaPendingLinkResponse(link.Name, link.WcaId, link.UserId))
            : WcaEndpoints.LinkExpired();
    }

    /// <summary><c>POST /api/me/ward-wca/link/confirm</c>: "Sí, es su cuenta". See <see cref="WcaAccountService.LinkWardAsync"/>.</summary>
    private static async Task<IResult> ConfirmLinkAsync(HttpContext http, WcaCookies cookies, WcaAccountService accounts, CancellationToken ct)
    {
        if (!Caller.TryGet(http.User, out var caller) || caller.ActingAs is not { } wardId)
        {
            return TypedResults.Unauthorized();
        }

        if (cookies.ReadPendingLink(http, wardId) is not { } link)
        {
            return WcaEndpoints.LinkExpired();
        }

        WcaCookies.DeletePendingLink(http);
        var error = await accounts.LinkWardAsync(link.Person, caller, wardId, link.Stamp, ct);
        return error is null ? TypedResults.NoContent() : AuthEndpoints.Problem(409, error, "No se ha podido vincular la cuenta de la WCA.");
    }

    private static Microsoft.AspNetCore.Http.HttpResults.NoContent CancelPendingLink(HttpContext http)
    {
        WcaCookies.DeletePendingLink(http);
        return TypedResults.NoContent();
    }
}
