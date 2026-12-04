// Remembers an in-progress form step in sessionStorage, keyed by path, so that after signing in the user
// returns to the same step. Every storage access is guarded: storage may be blocked or unavailable.

const PREFIX = 'ams:step:';

type StorageLike = Pick<Storage, 'getItem' | 'setItem' | 'removeItem'>;

function defaultStorage(): StorageLike | null {
  try {
    return typeof sessionStorage === 'undefined' ? null : sessionStorage;
  } catch {
    return null;
  }
}

export function saveStep(
  path: string,
  step: string,
  storage: StorageLike | null = defaultStorage(),
): void {
  try {
    storage?.setItem(PREFIX + path, step);
  } catch {
    /* storage unavailable: step restoration is best effort */
  }
}

/** Returns the stored step once (and clears it), or `null`. */
export function takeStep(
  path: string,
  storage: StorageLike | null = defaultStorage(),
): string | null {
  try {
    const value = storage?.getItem(PREFIX + path) ?? null;
    if (value !== null) storage?.removeItem(PREFIX + path);
    return value;
  } catch {
    return null;
  }
}

export function clearStep(path: string, storage: StorageLike | null = defaultStorage()): void {
  try {
    storage?.removeItem(PREFIX + path);
  } catch {
    /* ignore */
  }
}
