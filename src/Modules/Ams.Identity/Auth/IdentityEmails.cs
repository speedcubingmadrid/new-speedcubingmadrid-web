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

    public static TemplatedEmail WcaEmailRegistered(string to, string? name, string loginLink, Guid? accountId = null) => Build(
        "wca-email-registered", to, "Ya tienes una cuenta en AMS", accountId, new() { ["name"] = name, ["login_link"] = loginLink });

    public static TemplatedEmail WcaLinked(string to, string? name, string? wcaId, string closeSessionsLink, Guid? accountId = null) => Build(
        "wca-linked", to, "Has vinculado tu cuenta de la WCA", accountId,
        new() { ["name"] = name, ["wca_id"] = wcaId, ["has_wca_id"] = wcaId is not null, ["close_sessions_link"] = closeSessionsLink });

    public static TemplatedEmail WcaUnlinked(string to, string? name, string resetLink, string closeSessionsLink, Guid? accountId = null) => Build(
        "wca-unlinked", to, "Has desvinculado tu cuenta de la WCA", accountId,
        new() { ["name"] = name, ["reset_link"] = resetLink, ["close_sessions_link"] = closeSessionsLink });

    /// <summary>The board unlinked the WCA (panel): the account has no password, so the person chooses one at <paramref name="resetLink"/>.</summary>
    public static TemplatedEmail WcaUnlinkedByBoard(string to, string? name, string resetLink, Guid? accountId = null) => Build(
        "wca-unlinked-board", to, "Se ha desvinculado tu cuenta de la WCA", accountId,
        new() { ["name"] = name, ["reset_link"] = resetLink });

    /// <summary>To the invited e-mail: <paramref name="inviterName"/> asks them to become a guardian of <paramref name="wardName"/>.</summary>
    public static TemplatedEmail GuardianInvitation(string to, string inviterName, string wardName, string acceptLink) => Build(
        "guardian-invitation", to, "Te invitan a ser tutor de una cuenta de AMS", null,
        new() { ["inviter_name"] = inviterName, ["ward_name"] = wardName, ["accept_link"] = acceptLink });

    /// <summary>To the guardians already there: <paramref name="guardianName"/> is now also a guardian of <paramref name="wardName"/>.</summary>
    public static TemplatedEmail GuardianAdded(string to, string? name, string guardianName, string wardName, string accountLink, Guid? accountId = null) => Build(
        "guardian-added", to, "Hay un nuevo tutor en la cuenta de " + wardName, accountId,
        new() { ["name"] = name, ["guardian_name"] = guardianName, ["ward_name"] = wardName, ["account_link"] = accountLink });

    /// <summary>To a guardian removed by another guardian, by the board, or by the ward itself at 18 (<paramref name="byAdult"/>).</summary>
    public static TemplatedEmail GuardianRemoved(string to, string? name, string wardName, bool byBoard, Guid? accountId = null, bool byAdult = false) => Build(
        "guardian-removed", to, "Ya no eres tutor de la cuenta de " + wardName, accountId,
        new() { ["name"] = name, ["ward_name"] = wardName, ["by_board"] = byBoard ? "1" : null, ["by_adult"] = byAdult ? "1" : null });

    /// <summary>
    /// The 18th birthday of a ward. <paramref name="wardName"/> null: to the person itself; otherwise to one of its guardians.
    /// One mail per account and recipient (<paramref name="dedupKey"/>).
    /// </summary>
    public static TemplatedEmail WardAdult(string to, string? name, string? wardName, bool hasOwnAccess, string accountLink, Guid accountId, string dedupKey) =>
        Build(
            "ward-adult", to, wardName is null ? "Ya eres mayor de edad: tu cuenta de la AMS" : wardName + " ya es mayor de edad", accountId,
            new() { ["name"] = name, ["ward_name"] = wardName, ["has_own_access"] = hasOwnAccess ? "1" : null, ["account_link"] = accountLink })
        with { DeduplicationKey = dedupKey };

    /// <summary>To the child's own e-mail: create a password to enter the web with its own account.</summary>
    public static TemplatedEmail WardAccessInvitation(string to, string? wardName, string guardianName, string link, Guid? accountId = null) => Build(
        "ward-access-invitation", to, "Crea tu contraseña de AMS", accountId,
        new() { ["name"] = wardName, ["guardian_name"] = guardianName, ["link"] = link });

    public static TemplatedEmail WcaLoginHint(string to, string? name, string loginLink, Guid? accountId = null) => Build(
        "wca-login-hint", to, "Tu cuenta de AMS entra con la WCA", accountId, new() { ["name"] = name, ["login_link"] = loginLink });

    /// <summary>The WCA assigned a WCA ID. <paramref name="wardName"/> set: the mail goes to a guardian of that account.</summary>
    public static TemplatedEmail WcaIdAssigned(string to, string? name, string wcaId, string accountLink, Guid? accountId = null, string? wardName = null) => Build(
        "wca-id-assigned", to, wardName is null ? "Ya tienes WCA ID" : wardName + " ya tiene WCA ID", accountId,
        new() { ["name"] = name, ["wca_id"] = wcaId, ["account_link"] = accountLink, ["ward_name"] = wardName });

    /// <summary>To the board: a WCA ID or WCA account is already on another account. Usernames only.</summary>
    public static TemplatedEmail WcaConflictBoard(string to, string kind, string? wcaId, string wcaUserId, string? attemptedUsername, string? ownerUsername, string panelLink) => Build(
        "wca-conflict-board", to, "WCA ID ya vinculado", null,
        new()
        {
            ["kind"] = kind,
            ["is_signup"] = kind == "signup",
            ["is_mismatch"] = kind == "mismatch",
            ["is_nightly"] = kind == "nightly",
            ["wca_id"] = wcaId ?? "(sin WCA ID)",
            ["wca_user_id"] = wcaUserId,
            ["attempted_username"] = attemptedUsername ?? "(cuenta nueva)",
            ["owner_username"] = ownerUsername ?? "(desconocida)",
            ["panel_link"] = panelLink,
        });

    private static TemplatedEmail Build(string template, string to, string subject, Guid? accountId, Dictionary<string, object?> model)
    {
        if (model.TryGetValue("name", out var name) && name is string text)
        {
            model["name"] = string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }

        return new TemplatedEmail("identity/" + template, [to], subject, model, accountId, Category);
    }
}
