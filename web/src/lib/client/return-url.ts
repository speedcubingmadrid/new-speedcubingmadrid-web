// `returnUrl` handling. Same rule as the API (`ReturnUrl.IsSafe`): only same-site relative paths.

const MAX_LENGTH = 500;

export function isSafeReturnUrl(url: string | null | undefined): url is string {
  if (!url || url.length > MAX_LENGTH || url[0] !== '/') return false;
  // "//host" and "/\host" are protocol-relative for browsers.
  if (url.length > 1 && (url[1] === '/' || url[1] === '\\')) return false;
  for (const char of url) {
    const code = char.codePointAt(0) ?? 0;
    if (char === '\\' || code < 0x20 || (code >= 0x7f && code <= 0x9f)) return false;
  }
  return true;
}

/** Returns the URL when safe, otherwise the fallback. */
export function sanitizeReturnUrl(url: string | null | undefined, fallback = '/cuenta'): string {
  return isSafeReturnUrl(url) ? url : fallback;
}

/** Reads `?returnUrl=` from a search string. */
export function readReturnUrl(search: string, fallback = '/cuenta'): string {
  return sanitizeReturnUrl(new URLSearchParams(search).get('returnUrl'), fallback);
}

/**
 * Absolute URL on this site for a post-login redirect. The origin is fixed and the path is checked again, so even a
 * broken caller can never send the browser to another host or to a `javascript:` URL (CodeQL js/xss and
 * js/client-side-unvalidated-url-redirection).
 */
export function sameOriginHref(path: string, origin: string = window.location.origin): string {
  return origin + sanitizeReturnUrl(path);
}

export function loginUrl(returnUrl: string): string {
  return `/acceder?returnUrl=${encodeURIComponent(returnUrl)}`;
}

/**
 * Where to go after a successful login: the explicit `returnUrl` when there is one; otherwise `/cuenta`, or
 * `/cuenta/completar` when the profile still needs attention (`null` = profile unknown, e.g. the request failed).
 */
export function postLoginTarget(
  search: string,
  needsAttention: boolean | null,
  completePath = '/cuenta/completar',
): string {
  const explicit = new URLSearchParams(search).get('returnUrl');
  if (isSafeReturnUrl(explicit)) return explicit;
  return needsAttention ? completePath : '/cuenta';
}
