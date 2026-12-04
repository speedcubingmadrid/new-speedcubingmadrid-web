import { useEffect, useRef, useState } from 'react';
import { Alert } from '../ui';
import { describeRequestError } from '../../lib/client/errors';
import { http } from '../../lib/client/http';
import type { StatusResponse } from '../../lib/client/types';

type State =
  | { kind: 'working' }
  | { kind: 'confirmed' }
  | { kind: 'changed' }
  | { kind: 'failed'; message: string };

/** Consumes the e-mail token (single use, so only once even if the effect re-runs). */
export default function ConfirmEmail({ token }: { token: string }) {
  const [state, setState] = useState<State>({ kind: 'working' });
  const started = useRef(false);

  useEffect(() => {
    if (started.current) return;
    started.current = true;
    if (!token) {
      setState({
        kind: 'failed',
        message: 'Falta el enlace de confirmación. Abre de nuevo el enlace del correo.',
      });
      return;
    }
    http
      .post<StatusResponse>('/api/auth/confirm-email', { token })
      .then((res) => setState({ kind: res.status === 'email_changed' ? 'changed' : 'confirmed' }))
      .catch((error: unknown) =>
        setState({ kind: 'failed', message: describeRequestError(error) }),
      );
  }, [token]);

  if (state.kind === 'working') return <p role="status">Confirmando tu correo…</p>;
  if (state.kind === 'failed') {
    return (
      <div>
        <Alert kind="error">{state.message}</Alert>
        <p>
          <a href="/cuenta">Ir a mi cuenta</a> para pedir un enlace nuevo, o{' '}
          <a href="/acceder">iniciar sesión</a>.
        </p>
      </div>
    );
  }
  return (
    <div>
      <Alert kind="success">
        {state.kind === 'changed'
          ? 'Correo de acceso cambiado. Por seguridad hemos cerrado tus sesiones: inicia sesión con la nueva dirección.'
          : 'Correo confirmado.'}
      </Alert>
      <p>
        <a className="btn" href={state.kind === 'changed' ? '/acceder' : '/cuenta'}>
          {state.kind === 'changed' ? 'Iniciar sesión' : 'Ir a mi cuenta'}
        </a>
      </p>
    </div>
  );
}
