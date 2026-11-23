import { useState } from 'react';
import { Alert } from '../ui';
import { describeRequestError } from '../../lib/client/errors';
import { http } from '../../lib/client/http';
import type { StatusResponse } from '../../lib/client/types';

type State =
  { kind: 'ask' } | { kind: 'working' } | { kind: 'done' } | { kind: 'failed'; message: string };

/**
 * The "it was not me" link of the alert e-mails. Opening the page changes nothing (mail scanners and link previews
 * open links): the sessions are closed only when the person presses the button, which POSTs the token.
 */
export default function CloseSessions({ token }: { token: string }) {
  const [state, setState] = useState<State>(
    token
      ? { kind: 'ask' }
      : { kind: 'failed', message: 'Falta el enlace. Abre de nuevo el enlace del correo.' },
  );

  const close = async () => {
    setState({ kind: 'working' });
    try {
      await http.post<StatusResponse>('/api/auth/close-sessions', { token });
      http.resetCsrf();
      setState({ kind: 'done' });
    } catch (error) {
      setState({ kind: 'failed', message: describeRequestError(error) });
    }
  };

  if (state.kind === 'done') {
    return (
      <div>
        <Alert kind="success">
          Hemos cerrado todas las sesiones de tu cuenta. Si no reconoces el acceso, cambia ahora tu
          contraseña.
        </Alert>
        <p>
          <a className="btn" href="/recuperar">
            Cambiar la contraseña
          </a>{' '}
          <a href="/acceder">Iniciar sesión</a>
        </p>
      </div>
    );
  }

  return (
    <div>
      {state.kind === 'failed' && <Alert kind="error">{state.message}</Alert>}
      {state.kind !== 'failed' && (
        <>
          <p>
            Vas a cerrar la sesión de tu cuenta de AMS en todos los dispositivos, incluido este.
            Después tendrás que volver a iniciar sesión con tu contraseña.
          </p>
          <p>
            <button
              type="button"
              className="btn-button btn-button--danger"
              disabled={state.kind === 'working'}
              onClick={close}
            >
              {state.kind === 'working' ? 'Cerrando…' : 'Cerrar todas las sesiones'}
            </button>
          </p>
        </>
      )}
      <p>
        <a href="/acceder">Volver a acceder</a>
      </p>
    </div>
  );
}
