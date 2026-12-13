import { useEffect, useRef, useState } from 'react';
import { Alert } from '../ui';
import { describeRequestError } from '../../lib/client/errors';
import { http } from '../../lib/client/http';
import type { StatusResponse } from '../../lib/client/types';

type State = { kind: 'working' } | { kind: 'done' } | { kind: 'failed'; message: string };

/** Reactivates an account deactivated for inactivity with the e-mail link (single use, so only once). */
export default function ReactivateAccount({ token }: { token: string }) {
  const [state, setState] = useState<State>({ kind: 'working' });
  const started = useRef(false);

  useEffect(() => {
    if (started.current) return;
    started.current = true;
    if (!token) {
      setState({
        kind: 'failed',
        message: 'Falta el enlace de reactivación. Abre de nuevo el enlace del correo.',
      });
      return;
    }
    http
      .post<StatusResponse>('/api/auth/reactivate', { token })
      .then(() => setState({ kind: 'done' }))
      .catch((error: unknown) =>
        setState({ kind: 'failed', message: describeRequestError(error) }),
      );
  }, [token]);

  if (state.kind === 'working') return <p role="status">Reactivando tu cuenta…</p>;
  if (state.kind === 'failed') {
    return (
      <div>
        <Alert kind="error">{state.message}</Alert>
        <p>
          Si el enlace ha caducado, <a href="/acceder">intenta iniciar sesión</a> y pulsa «Reenviar
          el correo de activación».
        </p>
      </div>
    );
  }
  return (
    <div>
      <Alert kind="success">Tu cuenta vuelve a estar activa.</Alert>
      <p>
        <a className="btn" href="/acceder">
          Iniciar sesión
        </a>
      </p>
    </div>
  );
}
