using Ams.Messaging.Contracts;

namespace Ams.Identity.Auth;

/// <summary>
/// The identity e-mails as <see cref="TemplatedEmail"/>s: template ids <c>identity/*</c> (Messaging renders them, Spanish text
/// lives in <c>Templates/identity</c>). Links are built by the caller from <c>App:PublicBaseUrl</c>; tokens only ever appear
/// inside those links.
/// </summary>
internal static class IdentityEmails
{
    private const string Category = "security";

    public static TemplatedEmail ConfirmEmail(string to, string? name, string link, Guid? accountId = null) => Build(
        "confirm-email", to, "Confirma tu correo en AMS", accountId, new() { ["name"] = name, ["confirm_link"] = link });

    public static TemplatedEmail AlreadyRegistered(string to, string? name, string loginLink, string resetLink, Guid? accountId = null) => Build(
        "already-registered", to, "Ya tienes una cuenta en AMS", accountId, new() { ["name"] = name, ["login_link"] = loginLink, ["reset_link"] = resetLink });

    public static TemplatedEmail ResetPassword(string to, string? name, string link, Guid? accountId = null) => Build(
        "reset-password", to, "Restablece tu contraseña de AMS", accountId, new() { ["name"] = name, ["link"] = link });

    public static TemplatedEmail PasswordChanged(string to, string? name, string resetLink, string closeSessionsLink, Guid? accountId = null) => Build(
        "password-changed", to, "Tu contraseña de AMS ha cambiado", accountId, new() { ["name"] = name, ["reset_link"] = resetLink, ["close_sessions_link"] = closeSessionsLink });

    public static TemplatedEmail NewDevice(string to, string? name, string userAgent, string whenMadrid, string resetLink, string closeSessionsLink, Guid? accountId = null) => Build(
        "new-device", to, "Nuevo acceso a tu cuenta de AMS", accountId,
        new() { ["name"] = name, ["user_agent"] = userAgent, ["moment"] = whenMadrid, ["reset_link"] = resetLink, ["close_sessions_link"] = closeSessionsLink });

    public static TemplatedEmail ConfirmNewEmail(string to, string? name, string link, Guid? accountId = null) => Build(
        "confirm-new-email", to, "Confirma tu nuevo correo en AMS", accountId, new() { ["name"] = name, ["link"] = link });

    public static TemplatedEmail NewEmailAlreadyUsed(string to) => Build(
        "new-email-already-used", to, "Solicitud de cambio de correo en AMS", null, []);

    public static TemplatedEmail EmailChangeRequested(string to, string? name, string resetLink, Guid? accountId = null) => Build(
        "email-change-requested", to, "Solicitud de cambio de correo en tu cuenta de AMS", accountId, new() { ["name"] = name, ["reset_link"] = resetLink });

    public static TemplatedEmail EmailChanged(string to, string? name, string resetLink, string closeSessionsLink, Guid? accountId = null) => Build(
        "email-changed", to, "El correo de acceso de tu cuenta de AMS ha cambiado", accountId, new() { ["name"] = name, ["reset_link"] = resetLink, ["close_sessions_link"] = closeSessionsLink });

    public static TemplatedEmail TwoFactorReset(string to, string? name, string closeSessionsLink, Guid? accountId = null) => Build(
        "two-factor-reset", to, "Verificación en dos pasos desactivada en tu cuenta de AMS", accountId, new() { ["name"] = name, ["close_sessions_link"] = closeSessionsLink });

    public static TemplatedEmail AccountDeactivated(string to, string? name, string link, Guid? accountId = null) => Build(
        "account-deactivated", to, "Tu cuenta de AMS se ha desactivado por inactividad", accountId, new() { ["name"] = name, ["link"] = link });

    private static TemplatedEmail Build(string template, string to, string subject, Guid? accountId, Dictionary<string, object?> model)
    {
        if (model.TryGetValue("name", out var name) && name is string text)
        {
            model["name"] = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        return new TemplatedEmail("identity/" + template, [to], subject, model, accountId, Category);
    }
}
