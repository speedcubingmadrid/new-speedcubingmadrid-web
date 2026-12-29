// Auth-dependent state of the site header. The header HTML is micro-cached and shared by all visitors, so it never
// contains anything personal: this module decides, in the browser, which extra items to reveal. Pure + injectable
// storage/clock, unit tested.

export type HeaderState = 'anonymous' | 'user' | 'member';

/** `null` = not known yet (nothing auth-dependent is shown, space is reserved). */
export type HeaderKnowledge = HeaderState | null;

export interface HeaderVisibility {
  /** Galería (members only; main menu). */
  gallery: boolean;
  /** "Área socios" menu (members only; user area). */
  membersMenu: boolean;
  /** "Acceder / Registro" links (user area). */
  guestLinks: boolean;
  /** "Mi cuenta" link (user area). */
  account: boolean;
  /** "Hazte socio" button (not for members; user area). */
  join: boolean;
  /** "Panel" button to the admin panel (board members; user area). */
  panel: boolean;
}

/** What the header island knows about the visitor. */
export interface HeaderInfo {
  state: HeaderState;
  /** `GET /api/auth/session` `showAdminPanel` (absent = false). */
  showAdminPanel: boolean;
  /** First name of the child account a guardian is acting on (absent = the own account). */
  actingName?: string | null;
  /** The signed-in person tutors at least one account. */
  hasWards?: boolean;
}

export function visibilityFor(state: HeaderKnowledge, showAdminPanel = false): HeaderVisibility {
  const signedIn = state === 'user' || state === 'member';
  return {
    gallery: state === 'member',
    membersMenu: state === 'member',
    guestLinks: state === 'anonymous',
    account: signedIn,
    join: state === 'anonymous' || state === 'user',
    panel: signedIn && showAdminPanel,
  };
}

/** Versioned: bump when the cached shape changes (v2 added the admin-panel flag, v3 the acting state and wards). */
export const HEADER_CACHE_KEY = 'ams.header.v3';
/** Short on purpose: a membership change (payment, cancellation) shows up in the menu within minutes. */
export const HEADER_CACHE_TTL_MS = 3 * 60 * 1000;

export interface StorageLike {
  getItem(key: string): string | null;
  setItem(key: string, value: string): void;
  removeItem(key: string): void;
}

function browserStorage(): StorageLike | null {
  try {
    return typeof sessionStorage === 'undefined' ? null : sessionStorage;
  } catch {
    return null; // blocked storage
  }
}

function isState(value: unknown): value is HeaderState {
  return value === 'anonymous' || value === 'user' || value === 'member';
}

export function readCachedState(
  storage: StorageLike | null = browserStorage(),
  now = Date.now(),
): HeaderInfo | null {
  if (!storage) return null;
  try {
    const raw = storage.getItem(HEADER_CACHE_KEY);
    if (!raw) return null;
    const parsed: unknown = JSON.parse(raw);
    if (typeof parsed !== 'object' || parsed === null) return null;
    const { state, panel, acting, wards, at } = parsed as {
      state?: unknown;
      panel?: unknown;
      acting?: unknown;
      wards?: unknown;
      at?: unknown;
    };
    if (!isState(state) || typeof at !== 'number') return null;
    if (now - at >= HEADER_CACHE_TTL_MS || at > now) {
      storage.removeItem(HEADER_CACHE_KEY);
      return null;
    }
    return {
      state,
      showAdminPanel: panel === true,
      ...(typeof acting === 'string' ? { actingName: acting } : {}),
      ...(wards === true ? { hasWards: true } : {}),
    };
  } catch {
    return null;
  }
}

export function writeCachedState(
  info: HeaderInfo,
  storage: StorageLike | null = browserStorage(),
  now = Date.now(),
): void {
  try {
    storage?.setItem(
      HEADER_CACHE_KEY,
      JSON.stringify({
        state: info.state,
        panel: info.showAdminPanel,
        acting: info.actingName ?? null,
        wards: info.hasWards === true,
        at: now,
      }),
    );
  } catch {
    /* storage full or blocked: the header just asks again next time */
  }
}

/** Call on login, logout, registration, payment and cancel/reactivate (the same places that reset the CSRF token). */
export function clearCachedState(storage: StorageLike | null = browserStorage()): void {
  try {
    storage?.removeItem(HEADER_CACHE_KEY);
  } catch {
    /* ignore */
  }
}

/** `GET /api/auth/session` answer. */
export interface SessionAnswer {
  signedIn?: boolean;
  showAdminPanel?: boolean;
  actingName?: string | null;
  hasWards?: boolean;
}

export interface HeaderDeps {
  /** `GET /api/auth/session`: always 200, `signedIn: false` for visitors (a 401 is still read as signed out). */
  fetchSession: () => Promise<SessionAnswer>;
  /** `GET /api/me/membership`, only called once the visitor is known to be signed in. */
  fetchMembership: () => Promise<{ isMember: boolean }>;
  storage?: StorageLike | null;
  now?: () => number;
}

const isUnauthorized = (error: unknown) => (error as { status?: unknown } | null)?.status === 401;

const ANONYMOUS: HeaderInfo = { state: 'anonymous', showAdminPanel: false };

/**
 * Resolves the header info: cache first, then `GET /api/auth/session` (`signedIn: false` or 401 = signed out, stop)
 * and, when signed in, `GET /api/me/membership`; both answers are cached together. Any other failure of the session
 * call resolves to `null`
 * (unknown, not cached) so the caller can fall back to the public items. If only the membership call fails, the
 * visitor is shown as a signed-in non-member for now (not cached).
 */
export async function resolveHeaderState(deps: HeaderDeps): Promise<HeaderInfo | null> {
  const storage = deps.storage === undefined ? browserStorage() : deps.storage;
  const now = deps.now ?? Date.now;
  const cached = readCachedState(storage, now());
  if (cached) return cached;
  let session: SessionAnswer;
  try {
    session = await deps.fetchSession();
  } catch (error) {
    if (!isUnauthorized(error)) return null;
    session = { signedIn: false };
  }
  if (session.signedIn !== true) {
    writeCachedState(ANONYMOUS, storage, now());
    return ANONYMOUS;
  }
  const showAdminPanel = session.showAdminPanel === true;
  const extra: Pick<HeaderInfo, 'actingName' | 'hasWards'> = {
    ...(session.actingName ? { actingName: session.actingName } : {}),
    ...(session.hasWards === true ? { hasWards: true } : {}),
  };
  try {
    const membership = await deps.fetchMembership();
    const info: HeaderInfo = {
      state: membership.isMember ? 'member' : 'user',
      showAdminPanel,
      ...extra,
    };
    writeCachedState(info, storage, now());
    return info;
  } catch (error) {
    if (isUnauthorized(error)) {
      writeCachedState(ANONYMOUS, storage, now());
      return ANONYMOUS;
    }
    return { state: 'user', showAdminPanel, ...extra };
  }
}
