// Admin sign-in screen helpers: the Google start URL and the messages for `?login_error=` (set by the API callback).

export const GOOGLE_LOGIN_PATH = "/api/auth/admin-google";

const LOGIN_ERRORS: Record<string, string> = {
  wrong_domain:
    "Entra con tu cuenta @speedcubingmadrid.org. Las cuentas personales de Google no tienen acceso al panel.",
  email_unverified:
    "Google no ha confirmado el correo de esa cuenta. Prueba con tu cuenta @speedcubingmadrid.org.",
  not_allowed:
    "Tu cuenta no tiene acceso al panel. Pide a la junta que te añada al grupo de la junta o al de editores.",
  unavailable:
    "No se ha podido comprobar tu acceso con Google. Inténtalo de nuevo en unos minutos.",
  cancelled: "Has cancelado el acceso con Google.",
  reauth_mismatch:
    "Para confirmar tu identidad tienes que entrar con la misma cuenta de Google con la que abriste el panel.",
  failed: "No se ha podido completar el acceso con Google. Inténtalo de nuevo.",
};

/** Spanish message for a `login_error` code; unknown codes get the generic one, no code gets null. */
export function loginErrorMessage(code: string | null): string | null {
  if (!code) return null;
  return LOGIN_ERRORS[code] ?? (LOGIN_ERRORS.failed as string);
}

/** `/api/auth/admin-google?returnUrl=...`: back to the panel page the admin was on (only `/admin/...` paths). */
export function googleLoginUrl(pathname: string, search = ""): string {
  const params = new URLSearchParams(search);
  params.delete("login_error");
  const query = params.toString();
  const path = pathname.startsWith("/admin") && !pathname.startsWith("//") ? pathname : "/admin/";
  const back = path + (query ? `?${query}` : "");
  return `${GOOGLE_LOGIN_PATH}?returnUrl=${encodeURIComponent(back)}`;
}
