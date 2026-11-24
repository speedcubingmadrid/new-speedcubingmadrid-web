// Re-authentication flow for sensitive actions (API: 403 `reauth_required`, then POST /api/admin/reauth).
// Framework-free so it can be tested without a DOM; `components/ReauthModal.tsx` renders its state.

export interface ReauthResponse {
  /** `ok` when the API refreshed the session itself (development login). */
  status?: string | null;
  /** Google sign-in (M2.9): the browser must go there (OIDC `max_age=0`) and comes back to the panel. */
  redirectUrl?: string | null;
}

export interface ReauthState {
  open: boolean;
  busy: boolean;
  error: string | null;
}

export interface ReauthController {
  /** Opens the confirmation modal; resolves `true` after a successful re-authentication, `false` when cancelled. */
  request(): Promise<boolean>;
  /** "Continuar": calls the API. */
  confirm(): Promise<void>;
  /** "Cancelar". */
  cancel(): void;
  getState(): ReauthState;
  subscribe(listener: () => void): () => void;
}

const CLOSED: ReauthState = { open: false, busy: false, error: null };

export function createReauthController(
  post: () => Promise<ReauthResponse>,
  navigate: (url: string) => void,
): ReauthController {
  let state: ReauthState = CLOSED;
  let pending: {
    promise: Promise<boolean>;
    resolve: (ok: boolean) => void;
  } | null = null;
  const listeners = new Set<() => void>();

  const set = (next: ReauthState) => {
    state = next;
    listeners.forEach((listener) => listener());
  };

  const finish = (ok: boolean) => {
    const current = pending;
    pending = null;
    set(CLOSED);
    current?.resolve(ok);
  };

  return {
    // Concurrent sensitive calls share one modal and are all retried after one confirmation.
    request() {
      if (!pending) {
        let resolve: (ok: boolean) => void = () => undefined;
        const promise = new Promise<boolean>((r) => {
          resolve = r;
        });
        pending = { promise, resolve };
        set({ open: true, busy: false, error: null });
      }
      return pending.promise;
    },
    async confirm() {
      if (!pending || state.busy) return;
      set({ open: true, busy: true, error: null });
      try {
        const response = await post();
        if (response.redirectUrl) {
          // Leaves the page; the modal stays busy until the browser navigates away.
          navigate(response.redirectUrl);
          return;
        }
        if (response.status === "ok") {
          finish(true);
          return;
        }
        set({
          open: true,
          busy: false,
          error: "No se ha podido confirmar tu identidad. Inténtalo de nuevo.",
        });
      } catch {
        set({
          open: true,
          busy: false,
          error: "No se ha podido confirmar tu identidad. Inténtalo de nuevo.",
        });
      }
    },
    cancel() {
      if (pending) finish(false);
    },
    getState: () => state,
    subscribe(listener) {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
  };
}
