using Ams.SharedKernel.Auditing;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Ams.SharedKernel.Security;

/// <summary>
/// Endpoints about the person's own sign-in or own rights (password, e-mail, 2FA, sessions, WCA link, data export, deletion
/// request, joining with the own account) refuse while a guardian acts on a ward's account: 409 <c>acting_as_ward</c>. The web
/// hides them in that state; this is the server-side guard.
/// </summary>
public static class OwnAccountOnly
{
    public const string Code = "acting_as_ward";

    public static TBuilder RequireOwnAccount<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            var user = context.HttpContext.RequestServices.GetRequiredService<ICurrentUser>();
            if (user.ActingAsId is not null)
            {
                return TypedResults.Problem(
                    title: "Vuelve a tu cuenta para hacer esto.",
                    statusCode: StatusCodes.Status409Conflict,
                    extensions: new Dictionary<string, object?> { ["code"] = Code });
            }

            return await next(context);
        });
}
