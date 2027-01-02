import { useEffect, useState } from 'react';
import { ApiRequestError, http } from '../../lib/client/http';
import { describeRequestError } from '../../lib/client/errors';
import { handleUnauthorized } from '../account/hooks';

export type MembersView<T> =
  | { kind: 'loading' }
  | { kind: 'ready'; data: T }
  | { kind: 'not_member' }
  | { kind: 'not_found' }
  | { kind: 'error'; message: string };

/** GET of a members-only resource: 401 goes to the login, 403 means "not a member", 404 "no such gallery". */
export function useMembersResource<T>(url: string | null): MembersView<T> {
  const [view, setView] = useState<MembersView<T>>({ kind: 'loading' });
  useEffect(() => {
    if (url === null) {
      setView({ kind: 'not_found' });
      return;
    }

    const controller = new AbortController();
    http
      .get<T>(url, { signal: controller.signal })
      .then((data) => setView({ kind: 'ready', data }))
      .catch((error: unknown) => {
        if (controller.signal.aborted || handleUnauthorized(error)) return;
        if (error instanceof ApiRequestError && error.status === 403)
          setView({ kind: 'not_member' });
        else if (error instanceof ApiRequestError && error.status === 404)
          setView({ kind: 'not_found' });
        else setView({ kind: 'error', message: describeRequestError(error) });
      });
    return () => controller.abort();
  }, [url]);
  return view;
}
