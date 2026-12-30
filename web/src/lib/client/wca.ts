// WCA account (phase 1): "Entrar con la WCA", sign-up after a WCA sign-in and the link from "Mi cuenta".
// See docs/functional/accounts.md "Cuenta de la WCA" and docs/technical/identity.md "WCA account".
import { clearCachedState } from './header-state';
import { sanitizeReturnUrl } from './return-url';

/** `GET /api/auth/wca`. */
export interface WcaConfig {
  enabled: boolean;
}

/** `GET /api/auth/wca/signup`: prefill of `/registro?wca=1`. */
export interface WcaSignup {
  firstName: string;
  lastName: string;
  wcaId: string | null;
}

/** `GET /api/me/wca`. */
export interface WcaStatus {
  enabled: boolean;
  linked: boolean;
  wcaId: string | null;
  hasPassword: boolean;
  showNotice: boolean;
  /** Name on the linked WCA account. */
  wcaName?: string | null;
  /** WCA user number of the linked account. */
  wcaUserId?: number | null;
  /** Linked and the account had e-mail + password before (a WCA sign-up cannot be unlinked). */
  canUnlink?: boolean;
}

/** `GET /api/me/wca/link/pending`: the WCA account that came back from the WCA, waiting for "Sí, es mi cuenta". */
export interface WcaPendingLink {
  name: string;
  wcaId: string | null;
  wcaUserId: number;
}

/** Public WCA profile of a WCA ID. */
export function wcaProfileUrl(wcaId: string): string {
  return `https://www.worldcubeassociation.org/persons/${encodeURIComponent(wcaId)}`;
}

/** True on `/cuenta?tab=acceso&wca=confirm` (back from the WCA with an account to confirm before linking). */
export function isWcaLinkConfirm(search: string): boolean {
  return new URLSearchParams(search).get('wca') === 'confirm';
}

const WCA_ID = /^\d{4}[A-Za-z]{4}\d{2}$/;

/** A WCA ID such as `2015GARC01` (any letter case, surrounding spaces ignored). */
export function looksLikeWcaId(value: string): boolean {
  return WCA_ID.test(value.trim());
}

/** Start of the WCA sign-in (a full-page navigation: the API answers with a redirect to the WCA). */
export function wcaStartUrl(returnUrl?: string | null): string {
  const base = '/api/auth/wca/start';
  return returnUrl ? `${base}?returnUrl=${encodeURIComponent(sanitizeReturnUrl(returnUrl))}` : base;
}

/**
 * Call right before leaving for the WCA. The session changes on the way back (full-page redirects, no island runs),
 * so the header's cached "anonymous" state must go now or the menu keeps "Acceder / Registro" for minutes.
 */
export function forgetHeaderBeforeWca(): void {
  clearCachedState();
}

export const WCA_ERROR_MESSAGES: Record<string, string> = {
  cancelled: 'Has cancelado el acceso con la WCA.',
  failed: 'No hemos podido completar el acceso con la WCA. Vuelve a intentarlo.',
  unavailable: 'La WCA no responde ahora mismo. Inténtalo dentro de un rato.',
  wca_id_taken:
    'Tu WCA ID ya está en otra cuenta de esta web. Hemos avisado a la junta para resolverlo; te escribirán.',
  wca_id_has_account:
    'Ya tienes una cuenta en esta web con ese WCA ID. Entra con tu correo y contraseña y vincula la WCA desde Mi cuenta → Acceso.',
  wca_account_taken:
    'Esa cuenta de la WCA ya está vinculada a otra cuenta de esta web. Hemos avisado a la junta.',
  wca_id_mismatch:
    'El WCA ID de esa cuenta de la WCA no coincide con el que tenemos en tu ficha. Hemos avisado a la junta para revisarlo.',
  wca_already_linked: 'Tu cuenta ya está vinculada a la WCA.',
  account_inactive:
    'Tu cuenta está desactivada por inactividad. Revisa tu correo: te enviamos un enlace para reactivarla.',
  session_changed: 'Tu sesión ha cambiado mientras estabas en la WCA. Vuelve a intentarlo.',
  wca_signup_expired:
    'Han pasado más de 30 minutos. Vuelve a entrar con la WCA para crear tu cuenta.',
  wca_link_expired:
    'Han pasado más de 10 minutos desde que volviste de la WCA. Vuelve a vincular tu cuenta de la WCA.',
  wca_not_linked: 'Tu cuenta no está vinculada a la WCA.',
  wca_unlink_not_allowed:
    'Tu cuenta se creó con la WCA y no tiene correo y contraseña a los que volver, así que no se puede desvincular.',
  wca_no_own_access:
    'Esa cuenta de la WCA está vinculada a una cuenta que gestionan sus tutores. Pide a tu tutor que te dé acceso propio desde «Mi cuenta → Hijos y tutores».',
  has_own_access: 'Tiene acceso propio: puede vincular su cuenta de la WCA desde su cuenta.',
  not_acting: 'Entra en la cuenta de tu hijo para hacer esto.',
};

/** Spanish message of the `wca_error` query parameter the WCA callback adds, or null. */
export function wcaErrorFromSearch(search: string): string | null {
  const code = new URLSearchParams(search).get('wca_error');
  if (!code) return null;
  return WCA_ERROR_MESSAGES[code] ?? WCA_ERROR_MESSAGES.failed!;
}

/** True on `/registro?wca=1` (sign-up after a WCA sign-in that matched no account). */
export function isWcaSignup(search: string): boolean {
  return new URLSearchParams(search).get('wca') === '1';
}

/**
 * The link flow answers the WCA authorize URL to open. Only the WCA (https, *.worldcubeassociation.org) or this site
 * (the dev simulator) are accepted, so a broken answer can never send the browser elsewhere.
 */
export function isWcaAuthorizeUrl(url: string, origin: string): boolean {
  try {
    const parsed = new URL(url, origin);
    if (parsed.origin === origin) return parsed.pathname.startsWith('/api/dev/wca/');
    return (
      parsed.protocol === 'https:' &&
      (parsed.hostname === 'worldcubeassociation.org' ||
        parsed.hostname.endsWith('.worldcubeassociation.org'))
    );
  } catch {
    return false;
  }
}
