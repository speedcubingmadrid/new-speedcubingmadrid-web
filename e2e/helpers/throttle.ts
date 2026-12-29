import type { APIRequestContext, APIResponse } from '@playwright/test';

/**
 * Client-side pacing for the API rate limits that cannot be changed from the tests (the stack is read-only here):
 * - `auth-ip`: 20 requests/minute per client IP on `/api/auth/*` and `/api/altcha/challenge`
 *   (`Identity:RateLimits:AuthIpPerMinute`); `POST /api/membership/register` shares the policy.
 * - `membership-join`: 5 anonymous `POST /api/membership/join` per hour per IP (`Membership:Join:RateLimitPerHour`).
 *
 * Requests made by the helpers are recorded here and the browser requests are recorded by the `rateGuard` fixture,
 * so a test can wait (deliberately, not a fixed sleep) until the last minute has enough budget left.
 */
const WINDOW_MS = 60_000;
export const AUTH_WINDOW_MS = WINDOW_MS;
const LIMIT = 20;
const SAFETY = 2;
const hits: number[] = [];

export function isAuthIpPath(url: string): boolean {
  const path = new URL(url, 'https://localhost').pathname;
  return path.startsWith('/api/auth/') || path === '/api/altcha/challenge' || path === '/api/membership/register';
}

export function noteAuthHit(): void {
  hits.push(Date.now());
}

function prune(): void {
  const cutoff = Date.now() - WINDOW_MS;
  while (hits.length > 0 && hits[0]! < cutoff) hits.shift();
}

const wait = (ms: number) => new Promise<void>((resolve) => setTimeout(resolve, ms));

/** Waits one whole window: afterwards the server has forgotten every earlier request of this IP. */
export async function awaitFreshAuthWindow(): Promise<void> {
  await wait(WINDOW_MS + 1_000);
  hits.length = 0;
}

/** Waits until `needed` more `auth-ip` requests fit in the current minute. */
export async function awaitAuthBudget(needed: number): Promise<void> {
  for (;;) {
    prune();
    if (hits.length + needed <= LIMIT - SAFETY) return;
    const oldest = hits[0] ?? Date.now();
    await wait(Math.max(250, oldest + WINDOW_MS - Date.now() + 50));
  }
}

type Method = 'get' | 'post' | 'put' | 'delete';

/**
 * API call that respects the pacing above and, as a last resort, retries once when the server still answers 429
 * (another client shares the IP), waiting for `Retry-After`.
 */
export async function apiCall(
  request: APIRequestContext,
  method: Method,
  url: string,
  options: Parameters<APIRequestContext['post']>[1] = {},
): Promise<APIResponse> {
  const counted = isAuthIpPath(url);
  for (let attempt = 0; ; attempt++) {
    if (counted) {
      await awaitAuthBudget(1);
      noteAuthHit();
    }
    const res = await request[method](url, options);
    if (res.status() !== 429 || attempt >= 1) return res;
    const retryAfter = Number(res.headers()['retry-after'] ?? '30');
    await wait(Math.min(Math.max(retryAfter, 1), 65) * 1000);
  }
}
