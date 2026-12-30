using System.Net;
using System.Security.Claims;
using System.Text;
using Ams.Identity.Auth;
using Ams.Identity.Contracts;
using Ams.SharedKernel.Paging;
using Ams.SharedKernel.Security;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Ams.Identity.Admin;

internal sealed record ReauthResponse(string? Status, string? RedirectUrl);

internal sealed record UpdateRolesResponse(IReadOnlyList<string> Roles);

/// <summary>The signed-in admin. <c>DriveExport</c>: "Guardar en Drive" is configured (<c>Google:ExportFolderId</c>).</summary>
internal sealed record AdminMeResponse(string Email, string Name, IReadOnlyList<string> Roles, Guid? AccountId, DateTimeOffset? IdleExpiresAt, bool DriveExport = false);

/// <summary>
/// Admin session endpoints (<c>/api/admin/me</c>, <c>/api/admin/logout</c>), the dev-only login form
/// (<c>/api/dev/admin-login</c>, 404 unless <c>AdminAuth:DevLogin=true</c>) and the people endpoints.
/// </summary>
internal static class AdminEndpoints
{
    public const string DevLoginPath = "/api/dev/admin-login";

    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet(DevLoginPath, DevLoginPage).AllowAnonymous();
        endpoints.MapPost(DevLoginPath, DevLoginAction).AllowAnonymous();
        GoogleAdminLogin.Map(endpoints);

        // The response metadata below feeds the OpenAPI document that the panel's types are generated from (D-059).
        var admin = endpoints.MapGroup("/api/admin");

        // Any admin role (board or content editor).
        var session = admin.MapGroup(string.Empty).RequireAuthorization(AdminAuth.PolicyContentEditor)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        session.MapGet("/me", Me).Produces<AdminMeResponse>();
        session.MapGet("/csrf", (HttpContext http, IAntiforgery antiforgery) => TypedResults.Ok(IssueCsrf(http, antiforgery, http.User)));
        session.MapPost("/logout", Logout).Produces(StatusCodes.Status204NoContent);
        session.MapPost("/reauth", Reauth).Produces<ReauthResponse>();

        var people = admin.MapGroup("/people").RequireAuthorization(AdminAuth.PolicyBoard)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        people.MapGet(string.Empty, SearchPeople).Produces<PagedResult<PersonListItem>>();
        people.MapGet("/{id:guid}", GetPerson).Produces<PersonFile>().ProducesProblem(StatusCodes.Status404NotFound);
        people.MapPut("/{id:guid}", UpdatePerson).AddEndpointFilter<ValidationFilter<UpdatePersonBody>>()
            .Produces<PersonFile>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        // Changing who can see the panel button is a privilege change: needs a recent sign-in (403 reauth_required otherwise).
        people.MapPut("/{id:guid}/roles", UpdateRoles).AddEndpointFilter<ValidationFilter<UpdateRolesBody>>()
            .RequireAuthorization(AdminAuth.PolicyRecentAuth)
            .Produces<UpdateRolesResponse>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        people.MapPost("/{id:guid}/reveal", RevealPerson)
            .AddEndpointFilter<ValidationFilter<RevealPersonBody>>()
            .RequireAuthorization(AdminAuth.PolicyRecentAuth)
            .Produces<RevealPersonResponse>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound);

        // Account security (board only). Reading the state is a plain GET; the three actions need a recent sign-in and a reason.
        people.MapGet("/{id:guid}/security", GetSecurity).Produces<AccountSecurityState>().ProducesProblem(StatusCodes.Status404NotFound);
        people.MapPost("/{id:guid}/security/2fa-reset", ResetTwoFactor)
            .AddEndpointFilter<ValidationFilter<ResetTwoFactorBody>>()
            .RequireAuthorization(AdminAuth.PolicyRecentAuth)
            .Produces<AccountSecurityState>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        people.MapPost("/{id:guid}/security/unlock", UnlockAccount)
            .AddEndpointFilter<ValidationFilter<SecurityActionBody>>()
            .RequireAuthorization(AdminAuth.PolicyRecentAuth)
            .Produces<AccountSecurityState>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        people.MapPost("/{id:guid}/security/sessions/close", CloseSessions)
            .AddEndpointFilter<ValidationFilter<SecurityActionBody>>()
            .RequireAuthorization(AdminAuth.PolicyRecentAuth)
            .Produces<AccountSecurityState>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound);
        people.MapPost("/{id:guid}/security/wca-unlink", UnlinkWca)
            .AddEndpointFilter<ValidationFilter<SecurityActionBody>>()
            .RequireAuthorization(AdminAuth.PolicyRecentAuth)
            .Produces<AccountSecurityState>().ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);

        // Guardianships (phase 1b): read freely; adding or ending one needs a reason and a recent sign-in.
        people.MapGet("/{id:guid}/guardianships", ListGuardianships).Produces<Guardians.BoardGuardianshipsResponse>().ProducesProblem(StatusCodes.Status404NotFound);
        people.MapPost("/{id:guid}/guardianships", AddGuardianship)
            .AddEndpointFilter<ValidationFilter<AddGuardianshipBody>>()
            .RequireAuthorization(AdminAuth.PolicyRecentAuth)
            .Produces(StatusCodes.Status204NoContent).ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        people.MapPost("/{id:guid}/guardianships/{guardianshipId:guid}/end", EndGuardianship)
            .AddEndpointFilter<ValidationFilter<SecurityActionBody>>()
            .RequireAuthorization(AdminAuth.PolicyRecentAuth)
            .Produces(StatusCodes.Status204NoContent).ProducesValidationProblem().ProducesProblem(StatusCodes.Status404NotFound);

        // Panel home: what the board should look at (the open deletion requests come from the Membership dashboard).
        var pendings = admin.MapGroup("/pendings").RequireAuthorization(AdminAuth.PolicyBoard)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        pendings.MapGet(string.Empty, async (AdminPendingsService service, CancellationToken ct) => TypedResults.Ok(await service.GetAsync(ct)))
            .Produces<AdminPendingsResponse>();
        pendings.MapPost("/wca-conflicts/{id:guid}/review", ReviewWcaConflict)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);
        pendings.MapPost("/duplicates/dismiss", DismissDuplicate)
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);
        return endpoints;
    }

    // ---- session -----------------------------------------------------------------------------------------------------

    private static async Task<IResult> Me(HttpContext http, ClaimsPrincipal user0, Microsoft.Extensions.Options.IOptions<Ams.Google.GoogleOptions> google)
    {
        var user = user0;
        var auth = await http.AuthenticateAsync(AdminAuth.Scheme);
        var accountId = Guid.TryParse(user.FindFirstValue(AdminAuth.ClaimAccountId), out var id) ? id : (Guid?)null;
        return TypedResults.Ok(new AdminMeResponse(
            user.FindFirstValue(AdminAuth.ClaimEmail) ?? string.Empty,
            user.FindFirstValue(AdminAuth.ClaimName) ?? string.Empty,
            user.FindAll(ClaimTypes.Role).Select(c => c.Value).Order(StringComparer.Ordinal).ToArray(),
            accountId,
            auth.Properties?.ExpiresUtc,
            google.Value.DriveExportEnabled));
    }

    private static async Task<IResult> Logout(HttpContext http, ClaimsPrincipal user0)
    {
        await http.SignOutAsync(AdminAuth.Scheme);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Re-authentication for sensitive actions. Dev login: refreshes <c>auth_time</c> and answers <c>{status:"ok"}</c>.
    /// Google sessions get <c>{redirectUrl}</c> instead (OIDC <c>max_age=0</c>, back to the panel page the request came from).
    /// </summary>
    private static async Task<IResult> Reauth(HttpContext http, IAdminSignIn signIn, CancellationToken ct)
    {
        var current = await http.AuthenticateAsync(AdminAuth.Scheme);
        if (current.Properties?.Items.TryGetValue(AdminSessionRules.MethodItem, out var method) == true && method == AdminLoginMethods.Google)
        {
            var back = GoogleAdminLogin.SafeReturnUrl(Uri.TryCreate(http.Request.Headers.Referer.ToString(), UriKind.Absolute, out var referer)
                && referer.Host == http.Request.Host.Host ? referer.PathAndQuery : null);
            return TypedResults.Ok(new ReauthResponse(null, GoogleAdminLogin.StartPath + "?reauth=1&returnUrl=" + Uri.EscapeDataString(back)));
        }

        await signIn.RefreshAuthTimeAsync(http, ct);
        return TypedResults.Ok(new ReauthResponse("ok", null));
    }

    // ---- people ------------------------------------------------------------------------------------------------------

    private static async Task<IResult> SearchPeople(string? q, int? page, int? pageSize, AdminPeopleService people, CancellationToken ct) =>
        TypedResults.Ok(await people.SearchAsync(q, new PagedQuery(page ?? 1, pageSize ?? PagedQuery.DefaultPageSize), ct));

    private static async Task<IResult> GetPerson(Guid id, AdminPeopleService people, CancellationToken ct) =>
        await people.GetAsync(id, ct) is { } file ? TypedResults.Ok(file) : NotFound();

    private static async Task<IResult> UpdatePerson(Guid id, UpdatePersonBody body, AdminPeopleService people, CancellationToken ct) =>
        await people.UpdateAsync(id, body, ct);

    private static async Task<IResult> UpdateRoles(Guid id, UpdateRolesBody body, ClaimsPrincipal user, AccountRoleService roles, CancellationToken ct) =>
        await roles.SetAsync(id, body, user, ct);

    private static async Task<IResult> RevealPerson(Guid id, RevealPersonBody body, AdminPeopleService people, CancellationToken ct) =>
        await people.RevealAsync(id, body, ct);

    private static async Task<IResult> GetSecurity(Guid id, AccountSecurityService security, CancellationToken ct) =>
        await security.GetAsync(id, ct) is { } state ? TypedResults.Ok(state) : NotFound();

    private static async Task<IResult> ResetTwoFactor(Guid id, ResetTwoFactorBody body, ClaimsPrincipal user, AccountSecurityService security, CancellationToken ct)
    {
        // Same rule as erasure: a board member cannot strip the second factor of their own account from the panel
        // (a stolen admin session must not be able to weaken the member account behind it).
        if (Guid.TryParse(user.FindFirstValue(AdminAuth.ClaimAccountId), out var self) && self == id)
        {
            return AuthEndpoints.Problem(409, "cannot_reset_self", "No puedes desactivar tu propia verificación en dos pasos desde el panel.");
        }

        return await security.ResetTwoFactorAsync(id, body, ct);
    }

    private static async Task<IResult> UnlockAccount(Guid id, SecurityActionBody body, AccountSecurityService security, CancellationToken ct) =>
        await security.UnlockAsync(id, body, ct);

    private static async Task<IResult> CloseSessions(Guid id, SecurityActionBody body, AccountSecurityService security, CancellationToken ct) =>
        await security.CloseSessionsAsync(id, body, ct);

    private static async Task<IResult> UnlinkWca(Guid id, SecurityActionBody body, AccountSecurityService security, CancellationToken ct) =>
        await security.UnlinkWcaAsync(id, body, ct);

    private static async Task<IResult> ListGuardianships(Guid id, Guardians.GuardianshipService guardians, CancellationToken ct) =>
        await guardians.BoardListAsync(id, ct) is { } list ? TypedResults.Ok(list) : NotFound();

    private static async Task<IResult> AddGuardianship(Guid id, AddGuardianshipBody body, Guardians.GuardianshipService guardians, CancellationToken ct) =>
        BoardResult(await guardians.BoardAddAsync(id, body.GuardianUsername!, body.Reason!.Trim(), ct));

    private static async Task<IResult> EndGuardianship(Guid id, Guid guardianshipId, SecurityActionBody body, Guardians.GuardianshipService guardians, CancellationToken ct) =>
        BoardResult(await guardians.BoardEndAsync(id, guardianshipId, body.Reason!.Trim(), ct));

    private static async Task<IResult> ReviewWcaConflict(Guid id, ClaimsPrincipal user, AdminPendingsService service, CancellationToken ct) =>
        await service.ReviewConflictAsync(id, user, ct) ? TypedResults.NoContent() : NotFound();

    private static async Task<IResult> DismissDuplicate(DismissDuplicateBody body, ClaimsPrincipal user, AdminPendingsService service, CancellationToken ct) =>
        await service.DismissDuplicateAsync(body.AccountIds ?? [], user, ct) ? TypedResults.NoContent() : NotFound();

    private static IResult BoardResult(Guardians.GuardianResult result) => result.Error switch
    {
        null => TypedResults.NoContent(),
        Guardians.GuardianErrors.NotFound => NotFound(),
        Guardians.GuardianErrors.Cycle => AuthEndpoints.Problem(409, result.Error, "Esa persona no puede ser tutora de esta cuenta (es la misma o la tutela)."),
        Guardians.GuardianErrors.AlreadyGuardian => AuthEndpoints.Problem(409, result.Error, "Ya es tutora de esta cuenta."),
        Guardians.GuardianErrors.GuardianMinor => AuthEndpoints.Problem(409, result.Error, "Un menor de edad no puede ser tutor."),
        _ => AuthEndpoints.Problem(409, result.Error, "No se ha podido completar."),
    };

    /// <summary>
    /// Antiforgery tokens are bound to the signed-in principal. Issues one for <paramref name="principal"/> (the admin one) even
    /// though the default authentication scheme (member cookie) is a different user.
    /// </summary>
    internal static CsrfResponse IssueCsrf(HttpContext http, IAntiforgery antiforgery, ClaimsPrincipal principal)
    {
        var original = http.User;
        http.User = principal;
        try
        {
            return new CsrfResponse(AuthConstants.CsrfHeaderName, antiforgery.GetAndStoreTokens(http).RequestToken ?? string.Empty);
        }
        finally
        {
            http.User = original;
        }
    }

    internal static IResult NotFound() => AuthEndpoints.Problem(404, "not_found", "No existe.");

    // ---- dev login -----------------------------------------------------------------------------------------------------

    private static IResult DevLoginPage(HttpContext http, IOptions<AdminAuthOptions> options, IAntiforgery antiforgery)
    {
        if (!options.Value.DevLogin)
        {
            return TypedResults.NotFound();
        }

        var token = antiforgery.GetAndStoreTokens(http).RequestToken;
        var body = new StringBuilder()
            .Append("<form method=\"post\">")
            .Append(System.Globalization.CultureInfo.InvariantCulture, $"<input type=\"hidden\" name=\"{H(FormFieldName(http))}\" value=\"{H(token)}\">")
            .Append("<p><label>Correo<br><input name=\"email\" type=\"email\" required maxlength=\"254\" value=\"admin@example.test\"></label></p>")
            .Append("<p><label>Nombre<br><input name=\"name\" required maxlength=\"100\" value=\"Admin de pruebas\"></label></p>")
            .Append("<p><label>Rol<br><select name=\"role\"><option value=\"board\">Junta directiva</option><option value=\"content_editor\">Editor de contenido</option></select></label></p>")
            .Append("<button>Entrar</button></form>")
            .ToString();
        return Html(StatusCodes.Status200OK, Layout("Acceso al panel (desarrollo)", body));
    }

    private static async Task<IResult> DevLoginAction(HttpContext http, IOptions<AdminAuthOptions> options, IAntiforgery antiforgery, IAdminSignIn signIn)
    {
        if (!options.Value.DevLogin)
        {
            return TypedResults.NotFound();
        }

        if (!await antiforgery.IsRequestValidAsync(http))
        {
            return Html(StatusCodes.Status400BadRequest, Layout("Petición no válida", "<p>Falta el token del formulario. Vuelve a abrir la página.</p>"));
        }

        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        var email = form["email"].ToString();
        var name = form["name"].ToString().Trim();
        var role = form["role"].ToString();
        if (!IdentityValidation.TryNormalizeEmail(email, out var normalized)
            || name.Length is 0 or > 100
            || role is not (AdminAuth.RoleBoard or AdminAuth.RoleContentEditor))
        {
            return Html(StatusCodes.Status400BadRequest, Layout("Datos no válidos", "<p>Revisa el correo, el nombre y el rol.</p>"));
        }

        await signIn.SignInAsync(http, normalized, name, [role], AdminSignInOptions.Dev, http.RequestAborted);
        http.Response.Headers.CacheControl = "no-store";
        return new SeeOther("/admin/");
    }

    private static string FormFieldName(HttpContext http) =>
        http.RequestServices.GetRequiredService<IOptions<AntiforgeryOptions>>().Value.FormFieldName;

    private static string H(string? value) => WebUtility.HtmlEncode(value ?? string.Empty);

    private static HtmlResult Html(int status, string html) => new(status, html);

    private static string Layout(string title, string body) =>
        $$"""
        <!doctype html>
        <html lang="es"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
        <meta name="robots" content="noindex"><title>{{H(title)}}</title>
        <style>
        body{font:16px/1.5 system-ui,sans-serif;max-width:32rem;margin:2rem auto;padding:0 1rem}
        .banner{background:#fff3cd;border:1px solid #e0b100;padding:.5rem .75rem;border-radius:.4rem;font-weight:600}
        input,select{font:inherit;padding:.3rem;width:100%;box-sizing:border-box}
        button{font:inherit;padding:.5rem .9rem;cursor:pointer}
        </style></head><body>
        <p class="banner">Acceso de desarrollo &mdash; no es el acceso real con Google. Solo para desarrollo local.</p>
        <h1>{{H(title)}}</h1>
        {{body}}
        </body></html>
        """;

    private sealed class HtmlResult(int status, string html) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = status;
            httpContext.Response.ContentType = "text/html; charset=utf-8";
            httpContext.Response.Headers.CacheControl = "no-store";
            await httpContext.Response.WriteAsync(html, Encoding.UTF8, httpContext.RequestAborted);
        }
    }

    /// <summary>303 See Other: the browser follows a POST with a GET.</summary>
    private sealed class SeeOther(string location) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.StatusCode = StatusCodes.Status303SeeOther;
            httpContext.Response.Headers.Location = location;
            httpContext.Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        }
    }
}
