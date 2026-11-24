import { useCallback, useEffect, useState } from 'react';
import { describeRequestError } from '../../lib/client/errors';
import { ApiRequestError, http } from '../../lib/client/http';
import { loginUrl } from '../../lib/client/return-url';

/** Sends the visitor to the login page and back here afterwards (`returnUrl` is path + query only). */
export function redirectToLogin(): void {
  window.location.assign(loginUrl(window.location.pathname + window.location.search));
}

/** Calls `redirectToLogin` for a 401 and returns true; callers stop handling the error then. */
export function handleUnauthorized(error: unknown): boolean {
  if (error instanceof ApiRequestError && error.isUnauthorized) {
    redirectToLogin();
    return true;
  }
  return false;
}

export interface Resource<T> {
  data: T | null;
  error: string | null;
  loading: boolean;
  reload: () => Promise<void>;
  setData: (value: T) => void;
}

/** GETs a JSON resource once on mount; 401 redirects to the login page. */
export function useResource<T>(path: string): Resource<T> {
  const [data, setData] = useState<T | null>(null);
  const [error, setError] = useState<string | null>(null);
  const [loading, setLoading] = useState(true);

  const reload = useCallback(async () => {
    setLoading(true);
    try {
      setData(await http.get<T>(path));
      setError(null);
    } catch (e) {
      if (!handleUnauthorized(e)) setError(describeRequestError(e));
    } finally {
      setLoading(false);
    }
  }, [path]);

  useEffect(() => {
    void reload();
  }, [reload]);

  return { data, error, loading, reload, setData };
}
