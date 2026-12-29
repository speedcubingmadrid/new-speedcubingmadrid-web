// WCA account in "Mi cuenta" (phase 1): the fixed notice, the link form and the status.
// docs/functional/accounts.md "Cuenta de la WCA".
import { useEffect, useState } from 'react';
import { Alert } from '../ui';
import { describeRequestError } from '../../lib/client/errors';
import { ApiRequestError, http } from '../../lib/client/http';
import {
  forgetHeaderBeforeWca,
  isWcaAuthorizeUrl,
  WCA_ERROR_MESSAGES,
  wcaErrorFromSearch,
  type WcaStatus,
} from '../../lib/client/wca';
import { handleUnauthorized, type Resource } from './hooks';

/**
 * Fixed notice for accounts without WCA ID that are not linked: "Vincular mi cuenta de la WCA" opens the Acceso tab;
 * "Todavía no he competido" hides it until the next Madrid competition ends.
 */
export function WcaNotice({ status, onLink }: { status: Resource<WcaStatus>; onLink: () => void }) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  if (!status.data?.showNotice) return null;

  const notYet = async () => {
    setBusy(true);
    setError(null);
    try {
      await http.put('/api/me/wca/not-yet', {});
      await status.reload();
    } catch (e) {
      if (!handleUnauthorized(e)) setError(describeRequestError(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="alert" role="region" aria-label="Cuenta de la WCA">
      <p>
        <strong>¿Has competido alguna vez en un torneo oficial de la WCA?</strong> Vincula tu cuenta
        de la WCA: así tendremos tu WCA ID y entrarás en esta web con ella.
      </p>
      {error && <Alert kind="error">{error}</Alert>}
      <p className="form-actions">
        <button type="button" onClick={onLink}>
          Vincular mi cuenta de la WCA
        </button>
        <button
          type="button"
          className="btn-button btn-button--secondary"
          disabled={busy}
          onClick={() => void notYet()}
        >
          Todavía no he competido
        </button>
      </p>
    </div>
  );
}

/** "Acceso" tab: WCA status, or the link form (password needed; the password is removed afterwards). */
export function WcaAccess({ status }: { status: Resource<WcaStatus> }) {
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(() =>
    typeof window === 'undefined' ? null : wcaErrorFromSearch(window.location.search),
  );
  const [linked] = useState(
    () =>
      typeof window !== 'undefined' &&
      new URLSearchParams(window.location.search).get('wca') === 'linked',
  );
  const data = status.data;
  if (!data || (!data.enabled && !data.linked)) return null;

  const link = async () => {
    setBusy(true);
    setError(null);
    try {
      const { redirectUrl } = await http.post<{ redirectUrl: string }>('/api/me/wca/link', {
        password,
        returnUrl: '/cuenta?tab=acceso',
      });
      if (!isWcaAuthorizeUrl(redirectUrl, window.location.origin)) throw new ApiRequestError(500);
      forgetHeaderBeforeWca();
      window.location.assign(redirectUrl);
    } catch (e) {
      setBusy(false);
      if (handleUnauthorized(e)) return;
      setError(
        e instanceof ApiRequestError && e.code && e.code in WCA_ERROR_MESSAGES
          ? WCA_ERROR_MESSAGES[e.code]!
          : describeRequestError(e),
      );
    }
  };

  if (data.linked) {
    return (
      <section className="account-section" aria-labelledby="wca-title">
        <h3 id="wca-title">Cuenta de la WCA</h3>
        {linked && <Alert kind="success">Has vinculado tu cuenta de la WCA.</Alert>}
        <p>
          Tu cuenta está vinculada a la WCA y entras con el botón «Entrar con la WCA».{' '}
          {data.wcaId ? (
            <>
              Tu WCA ID es <strong>{data.wcaId}</strong>.
            </>
          ) : (
            'Todavía no tienes WCA ID: lo añadiremos solos cuando la WCA publique los resultados de tu primera competición.'
          )}
        </p>
      </section>
    );
  }

  return (
    <section className="account-section" aria-labelledby="wca-title">
      <h3 id="wca-title">Vincular mi cuenta de la WCA</h3>
      {error && <Alert kind="error">{error}</Alert>}
      <p>
        Al vincularla, entrarás en esta web con tu cuenta de la WCA y tendremos tu WCA ID. Tu
        contraseña de esta web y la verificación en dos pasos se eliminarán y se cerrarán tus otras
        sesiones. Tu cuota y tu historial no cambian.
      </p>
      <form
        method="post"
        className="form"
        noValidate
        onSubmit={(e) => {
          e.preventDefault();
          void link();
        }}
      >
        <div className="field">
          <label htmlFor="wca-link-password">Contraseña actual</label>
          <input
            id="wca-link-password"
            type="password"
            autoComplete="current-password"
            value={password}
            onChange={(e) => setPassword(e.target.value)}
          />
        </div>
        <button type="submit" disabled={busy || password === ''}>
          {busy ? 'Abriendo la WCA…' : 'Ir a la WCA para vincular'}
        </button>
      </form>
    </section>
  );
}

/**
 * Join wizard, signed in: "¿Ya has competido alguna vez?" for accounts without WCA ID that are not linked. Optional; the
 * link itself is done from "Mi cuenta" (it needs the password and removes it).
 */
export function WcaJoinHint() {
  const [status, setStatus] = useState<WcaStatus | null>(null);
  useEffect(() => {
    http.get<WcaStatus>('/api/me/wca').then(setStatus, () => setStatus(null));
  }, []);
  if (!status?.showNotice) return null;
  return (
    <Alert kind="info">
      <strong>¿Ya has competido alguna vez en un torneo de la WCA?</strong> Puedes vincular tu
      cuenta de la WCA cuando quieras desde <a href="/cuenta?tab=acceso">Mi cuenta → Acceso</a>. No
      es necesario para hacerte socio.
    </Alert>
  );
}
