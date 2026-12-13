// Simple cookie information notice (board decision 2026-12-12): the site only uses strictly necessary cookies, so there is
// nothing to accept or reject; the notice just informs once. The dismissal is remembered in localStorage (on the device
// only, never sent to the server); when storage is unavailable the notice simply shows again on the next page.

export const COOKIE_NOTICE_KEY = 'ams-cookie-notice';
export const COOKIE_NOTICE_VALUE = '1';

type Store = Pick<Storage, 'getItem' | 'setItem'>;

function storage(): Store | null {
  try {
    return window.localStorage;
  } catch {
    return null;
  }
}

/** True until the visitor has closed the notice on this device. */
export function shouldShowCookieNotice(store: Store | null = storage()): boolean {
  try {
    return store?.getItem(COOKIE_NOTICE_KEY) !== COOKIE_NOTICE_VALUE;
  } catch {
    return true;
  }
}

/** Remembers the dismissal (best effort). */
export function rememberCookieNotice(store: Store | null = storage()): void {
  try {
    store?.setItem(COOKIE_NOTICE_KEY, COOKIE_NOTICE_VALUE);
  } catch {
    // Private mode or blocked storage: the notice will show again, which is harmless.
  }
}

/** Shows `#cookie-notice` unless dismissed and wires its close button. */
export function installCookieNotice(
  doc: Document = document,
  store: Store | null = storage(),
): void {
  const notice = doc.getElementById('cookie-notice');
  if (!notice || !shouldShowCookieNotice(store)) return;
  notice.hidden = false;
  notice.querySelector('button')?.addEventListener('click', () => {
    rememberCookieNotice(store);
    notice.hidden = true;
  });
}
