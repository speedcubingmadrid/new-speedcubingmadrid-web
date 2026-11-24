using Ams.Membership.Contracts;
using Ams.SharedKernel.Auditing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Ams.Membership.Endpoints;

internal sealed record GuardianResponse(string FullName, string? Nif, string Email, string? Phone);

internal sealed record ProfileResponse(
    string? Nif,
    string? Phone,
    DateOnly? BirthDate,
    bool IsMinor,
    bool IsUnder14,
    bool ProfileComplete,
    GuardianResponse? Guardian,
    bool GuardianDecisionPending);

internal sealed record UpdateProfileBody(string? Nif = null, string? Phone = null, DateOnly? BirthDate = null);

internal sealed record GuardianBody(string FullName = "", string? Nif = null, string Email = "", string? Phone = null);

internal sealed record ConsentBody(string Type = "", bool Granted = false, string TextVersion = "");

internal sealed record SetConsentsBody(List<ConsentBody>? Consents = null);

/// <summary>
/// Routes under <c>/api/me</c> for the signed-in account: profile, guardian data and consents (M2.7). Cookie auth; the CSRF
/// header on mutations is enforced by the Identity pipeline. Error bodies are ValidationProblem with stable codes per field.
/// </summary>
internal static class MembershipEndpoints
{
    public static IEndpointRouteBuilder Map(IEndpointRouteBuilder endpoints)
    {
        var me = endpoints.MapGroup("/api/me")
            .RequireAuthorization()
            .AddEndpointFilter(NoStoreFilter);
        me.MapGet("/profile", GetProfile);
        me.MapPut("/profile", UpdateProfile);
        me.MapPut("/guardian-data", SaveGuardian);
        me.MapDelete("/guardian-data", DeleteGuardian);
        me.MapPost("/guardian-data/keep", KeepGuardian);
        me.MapGet("/consents", GetConsents);
        me.MapPut("/consents", SetConsents);
        return endpoints;
    }

    private static ValueTask<object?> NoStoreFilter(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        context.HttpContext.Response.Headers.CacheControl = "no-store";
        return next(context);
    }

    /// <summary>The account being managed: the one acted on behalf of (guardian mode, later) or the signed-in one.</summary>
    private static bool TryGetAccounts(ICurrentUser user, out Guid subject, out Guid actor)
    {
        subject = actor = default;
        if (user.AccountId is not { } real)
        {
            return false;
        }

        actor = real;
        subject = user.ActingAsId ?? real;
        return true;
    }

    private static IResult ToResult(MembershipResult result) => result.Outcome switch
    {
        MembershipOutcome.Ok => TypedResults.NoContent(),
        MembershipOutcome.NotFound => TypedResults.NotFound(),
        _ => TypedResults.ValidationProblem(result.Errors!.ToDictionary(e => e.Key, e => e.Value)),
    };

    private static Microsoft.AspNetCore.Http.HttpResults.ValidationProblem BodyRequired() =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["body"] = ["body_required"] });

    private static async Task<IResult> GetProfile(ICurrentUser user, IMembershipApi api, CancellationToken ct)
    {
        if (!TryGetAccounts(user, out var subject, out _))
        {
            return TypedResults.Unauthorized();
        }

        var profile = await api.GetProfileAsync(subject, ct);
        return profile is null
            ? TypedResults.NotFound()
            : TypedResults.Ok(new ProfileResponse(
                profile.Nif,
                profile.Phone,
                profile.BirthDate,
                profile.IsMinor,
                profile.IsUnder14,
                profile.ProfileComplete,
                profile.Guardian is null ? null : new GuardianResponse(profile.Guardian.FullName, profile.Guardian.Nif, profile.Guardian.Email, profile.Guardian.Phone),
                profile.GuardianDecisionPending));
    }

    private static async Task<IResult> UpdateProfile(UpdateProfileBody? body, ICurrentUser user, IMembershipApi api, CancellationToken ct)
    {
        if (!TryGetAccounts(user, out var subject, out _))
        {
            return TypedResults.Unauthorized();
        }

        return body is null ? BodyRequired() : ToResult(await api.UpdateProfileAsync(subject, body.Nif, body.Phone, body.BirthDate, ct));
    }

    private static async Task<IResult> SaveGuardian(GuardianBody? body, ICurrentUser user, IMembershipApi api, CancellationToken ct)
    {
        if (!TryGetAccounts(user, out var subject, out _))
        {
            return TypedResults.Unauthorized();
        }

        return body is null
            ? BodyRequired()
            : ToResult(await api.SaveGuardianDataAsync(subject, new GuardianData(body.FullName, body.Nif, body.Email, body.Phone), ct));
    }

    private static async Task<IResult> DeleteGuardian(ICurrentUser user, IMembershipApi api, CancellationToken ct) =>
        TryGetAccounts(user, out var subject, out _) ? ToResult(await api.DeleteGuardianDataAsync(subject, ct)) : TypedResults.Unauthorized();

    private static async Task<IResult> KeepGuardian(ICurrentUser user, IMembershipApi api, CancellationToken ct) =>
        TryGetAccounts(user, out var subject, out _) ? ToResult(await api.KeepGuardianDataAsync(subject, ct)) : TypedResults.Unauthorized();

    private static async Task<IResult> GetConsents(ICurrentUser user, IMembershipApi api, CancellationToken ct) =>
        TryGetAccounts(user, out var subject, out _) ? TypedResults.Ok(await api.GetConsentsAsync(subject, ct)) : TypedResults.Unauthorized();

    private static async Task<IResult> SetConsents(SetConsentsBody? body, ICurrentUser user, IMembershipApi api, CancellationToken ct)
    {
        if (!TryGetAccounts(user, out var subject, out var actor))
        {
            return TypedResults.Unauthorized();
        }

        if (body?.Consents is null)
        {
            return BodyRequired();
        }

        var answers = body.Consents.Select(c => new ConsentAnswer(c.Type, c.Granted, c.TextVersion)).ToArray();
        return ToResult(await api.SetConsentsAsync(subject, actor, answers, ct));
    }
}
