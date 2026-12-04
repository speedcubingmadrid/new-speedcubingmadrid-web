// Polling of `GET /api/membership/session-status` on the thank-you page. The webhook may arrive a few seconds
// after the browser returns from Stripe, so we ask every 2 s for up to 30 s.

export type SessionStatus = 'member' | 'processing' | 'open' | 'expired';
export type PollOutcome = SessionStatus | 'timeout' | 'unauthorized' | 'not_found';

export const POLL_INTERVAL_MS = 2000;
export const POLL_TIMEOUT_MS = 30000;

export interface PollOptions {
  fetchStatus: () => Promise<SessionStatus>;
  intervalMs?: number;
  timeoutMs?: number;
  /** Aborts the loop (component unmounted); the promise then resolves with `timeout`. */
  signal?: AbortSignal;
}

function failureOutcome(error: unknown): PollOutcome | null {
  const status = (error as { status?: number } | null)?.status;
  if (status === 401) return 'unauthorized';
  if (status === 404) return 'not_found';
  return null; // network blips and 5xx: keep trying until the timeout
}

/** Resolves with the first conclusive status (`member`, `open`, `expired`) or `timeout` after `timeoutMs`. */
export async function pollSessionStatus(options: PollOptions): Promise<PollOutcome> {
  const interval = options.intervalMs ?? POLL_INTERVAL_MS;
  const timeout = options.timeoutMs ?? POLL_TIMEOUT_MS;
  let elapsed = 0;
  for (;;) {
    if (options.signal?.aborted) return 'timeout';
    try {
      const status = await options.fetchStatus();
      if (status !== 'processing') return status;
    } catch (error) {
      const outcome = failureOutcome(error);
      if (outcome) return outcome;
    }
    if (elapsed >= timeout) return 'timeout';
    await new Promise((resolve) => setTimeout(resolve, interval));
    elapsed += interval;
  }
}
