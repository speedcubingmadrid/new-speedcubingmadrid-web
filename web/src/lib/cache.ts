// In-process micro-cache for anonymous content pages. Pure logic, unit tested.
import { timingSafeEqual } from 'node:crypto';

export interface CachedPage {
  status: number;
  headers: [string, string][];
  body: ArrayBuffer;
  expiresAt: number;
}

export const CACHE_TTL_MS = 10 * 60 * 1000;
const MAX_ENTRIES = 200;

const store = new Map<string, CachedPage>();

export function cacheGet(key: string, now = Date.now()): CachedPage | undefined {
  const entry = store.get(key);
  if (!entry) return undefined;
  if (entry.expiresAt <= now) {
    store.delete(key);
    return undefined;
  }
  return entry;
}

export function cacheSet(
  key: string,
  entry: Omit<CachedPage, 'expiresAt'>,
  now = Date.now(),
): void {
  if (store.size >= MAX_ENTRIES) {
    const oldest = store.keys().next();
    if (!oldest.done) store.delete(oldest.value);
  }
  store.set(key, { ...entry, expiresAt: now + CACHE_TTL_MS });
}

export function cachePurge(): number {
  const count = store.size;
  store.clear();
  return count;
}

/** Constant-time string comparison (length is not secret here, only content). */
export function safeEqual(a: string, b: string): boolean {
  const ba = Buffer.from(a);
  const bb = Buffer.from(b);
  if (ba.length !== bb.length) {
    timingSafeEqual(ba, ba);
    return false;
  }
  return timingSafeEqual(ba, bb);
}

/** Authorises a purge request. Disabled (always false) when the secret is unset or empty. */
export function isPurgeAuthorized(
  secret: string | undefined,
  authorization: string | null,
): boolean {
  if (!secret) return false;
  const prefix = 'Bearer ';
  const provided = authorization?.startsWith(prefix) ? authorization.slice(prefix.length) : '';
  return safeEqual(provided, secret);
}

/** Personal pages: never stored in the micro-cache and always sent with `Cache-Control: private, no-store`. */
const PERSONAL_PREFIXES = [
  '/acceder',
  '/registro',
  '/recuperar',
  '/confirmar-correo',
  '/reactivar-cuenta',
  '/tutela',
  '/acceso-propio',
  '/cuenta',
  '/hazte-socio',
  '/area-socios',
  '/galerias',
];

export function isPersonalPath(path: string): boolean {
  return PERSONAL_PREFIXES.some((p) => path === p || path.startsWith(`${p}/`));
}

/** A response may be cached only for anonymous GETs without cookies, 200, no Set-Cookie, on non-personal paths. */
export function isCacheableRequest(method: string, path: string, hasCookie: boolean): boolean {
  if (method !== 'GET' || hasCookie) return false;
  if (isPersonalPath(path)) return false;
  return !path.startsWith('/_') && !path.startsWith('/api/') && !path.startsWith('/admin');
}
