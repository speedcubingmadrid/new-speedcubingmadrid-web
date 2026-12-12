// "Cerrar sesión" from the header menu and from Mi cuenta > Acceso: one implementation (framework-free, unit tested).
import { ApiRequestError } from './http';

export interface SignOutDeps {
  post: () => Promise<unknown>;
  /** Forgets the CSRF token and the cached header state (both belong to the signed-in user). */
  reset: () => void;
  navigate: (url: string) => void;
}

/** Where the browser goes after signing out: the sign-in page, ready for another account. */
export const SIGNED_OUT_URL = '/acceder';

/**
 * Ends the session and leaves the page. A 401 means the session was already gone: same outcome. Any other failure is
 * rethrown and the person stays signed in (the caller shows the error).
 */
export async function signOut(deps: SignOutDeps): Promise<void> {
  try {
    await deps.post();
  } catch (error) {
    if (!(error instanceof ApiRequestError && error.status === 401)) throw error;
  }
  deps.reset();
  deps.navigate(SIGNED_OUT_URL);
}
