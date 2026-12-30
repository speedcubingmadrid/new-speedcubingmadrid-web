import { useEffect, useState } from 'react';
import { Alert } from '../ui';
import { describeRequestError } from '../../lib/client/errors';
import { guardianError } from '../../lib/client/guardians';
import { clearCachedState } from '../../lib/client/header-state';
import { ApiRequestError, http } from '../../lib/client/http';
import { loginUrl } from '../../lib/client/return-url';

type State =
  | { kind: 'loading' }
  | { kind: 'invalid'; message: string }
  | { kind: 'ready'; wardName: string; signedIn: boolean }
  | { kind: 'done'; wardName: string };

function errorText(error: unknown): string {
  return error instanceof ApiRequestError
    ? guardianError(error.code, describeRequestError(error))
    : describeRequestError(error);
}

/**
 * `/tutela?token=`: accepts an invitation to tutor a child's account. Shows whose account it is; the visitor signs in
 * (or registers) first and comes back here, then accepts from the own account.
 */
export default function AcceptGuardianship({ token }: { token: string }) {
  const [state, setState] = useState<State>({ kind: 'loading' });
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!token) {
      setState({
        kind: 'invalid',
        message: 'Falta el enlace de la invitación. Abre de nuevo el enlace del correo.',
      });
      return;
    }
    let active = true;
    void (async () => {
      try {
        const info = await http.get<{ wardName: string }>(
          `/api/auth/guardian-invitations?token=${encodeURIComponent(token)}`,
        );
        const session = await http
          .get<{ signedIn?: boolean }>('/api/auth/session')
          .catch(() => ({ signedIn: false }));
        if (active)
          setState({ kind: 'ready', wardName: info.wardName, signedIn: session.signedIn === true });
      } catch (e) {
        if (active) setState({ kind: 'invalid', message: errorText(e) });
      }
    })();
    return () => {
      active = false;
    };
  }, [token]);

  const accept = async (wardName: string) => {
    setBusy(true);
    setError(null);
    try {
      await http.post('/api/me/guardian-invitations/accept', { token });
      clearCachedState();
      setState({ kind: 'done', wardName });
    } catch (e) {
      setError(errorText(e));
    } finally {
      setBusy(false);
    }
  };

  if (state.kind === 'loading') return <p role="status">Comprobando la invitación…</p>;
  if (state.kind === 'invalid') {
    return (
      <div>
        <Alert kind="error">{state.message}</Alert>
        <p>Pide a quien te invitó que te envíe una invitación nueva desde su cuenta.</p>
      </div>
    );
  }
  if (state.kind === 'done') {
    return (
      <div>
        <Alert kind="success">Ya eres tutor de la cuenta de {state.wardName}.</Alert>
        <p>
          <a className="btn" href="/cuenta?tab=hijos">
            Ir a Hijos y tutores
          </a>
        </p>
      </div>
    );
  }

  const here = `/tutela?token=${encodeURIComponent(token)}`;
  return (
    <div>
      <p>
        Te han invitado a ser tutor de la cuenta de <strong>{state.wardName}</strong> en la
        Asociación Madrileña de Speedcubing. Como tutor podrás gestionar sus datos, su cuota de
        socio y sus consentimientos.
      </p>
      {state.signedIn ? (
        <>
          {error && <Alert kind="error">{error}</Alert>}
          <button
            type="button"
            disabled={busy}
            aria-disabled={busy}
            onClick={() => void accept(state.wardName)}
          >
            {busy ? 'Aceptando…' : 'Aceptar la tutela'}
          </button>
        </>
      ) : (
        <>
          <p>Para aceptarla necesitas tu propia cuenta de AMS (mayor de edad).</p>
          <p>
            <a className="btn" href={loginUrl(here)}>
              Iniciar sesión
            </a>{' '}
            ¿No tienes cuenta? <a href="/registro">Regístrate</a> y vuelve a abrir el enlace del
            correo.
          </p>
        </>
      )}
    </div>
  );
}
