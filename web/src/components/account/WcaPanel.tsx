// WCA account in "Mi cuenta" (phase 1): the fixed notice, the link form, the confirmation of the WCA account that came
// back, the status and the unlink form.
// docs/functional/accounts.md "Cuenta de la WCA".
import { zodResolver } from '@hookform/resolvers/zod';
import { useEffect, useState } from 'react';
import { useForm } from 'react-hook-form';
import type { z } from 'zod';
import { applyApiError } from '../form-utils';
import { Alert, Field, SubmitButton } from '../ui';
import { unlinkWcaSchema } from '../../lib/client/schemas';
import { describeRequestError } from '../../lib/client/errors';
import { ApiRequestError, http } from '../../lib/client/http';
import {
  forgetHeaderBeforeWca,
  isWcaAuthorizeUrl,
  isWcaLinkConfirm,
  WCA_ERROR_MESSAGES,
  wcaErrorFromSearch,
  wcaProfileUrl,
  type WcaPendingLink,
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
        <button type="button" className="btn-button" onClick={onLink}>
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

/** Back from the WCA with an account to link: show whose it is and ask before linking (the browser may hold another WCA session). */
function WcaLinkConfirm({ onDone }: { onDone: (linked: boolean) => void }) {
  const [pending, setPending] = useState<WcaPendingLink | null>(null);
  const [state, setState] = useState<'loading' | 'ready' | 'busy' | 'rejected' | 'gone'>('loading');
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    // The query has done its job: a reload must not ask again.
    window.history.replaceState(null, '', '/cuenta?tab=acceso');
    http.get<WcaPendingLink>('/api/me/wca/link/pending').then(
      (p) => {
        setPending(p);
        setState('ready');
      },
      (e: unknown) => {
        if (handleUnauthorized(e)) return;
        setState('gone');
        setError(wcaErrorMessage(e));
      },
    );
  }, []);

  const confirm = async () => {
    setState('busy');
    setError(null);
    try {
      await http.post('/api/me/wca/link/confirm');
      http.resetCsrf(); // the session was re-issued with a new security stamp
      onDone(true);
    } catch (e) {
      if (handleUnauthorized(e)) return;
      setState('gone');
      setError(wcaErrorMessage(e));
    }
  };

  const reject = async () => {
    setState('busy');
    try {
      await http.del('/api/me/wca/link/pending');
    } catch {
      /* the cookie expires by itself in a few minutes */
    }
    setState('rejected');
  };

  if (state === 'loading') return null;
  if (state === 'gone') return error ? <Alert kind="error">{error}</Alert> : null;
  if (state === 'rejected') {
    return (
      <Alert kind="info">
        No hemos vinculado nada. Si en este navegador tenías abierta la cuenta de la WCA de otra
        persona, entra en{' '}
        <a href="https://www.worldcubeassociation.org" target="_blank" rel="noopener noreferrer">
          worldcubeassociation.org
        </a>
        , cierra esa sesión y vuelve a vincular la tuya.
      </Alert>
    );
  }

  return (
    <div className="alert" role="region" aria-label="Confirmar la cuenta de la WCA">
      <p>
        <strong>¿Es esta tu cuenta de la WCA?</strong> La WCA nos ha devuelto la cuenta de{' '}
        <strong>{pending!.name}</strong>{' '}
        {pending!.wcaId ? (
          <>
            (WCA ID <strong>{pending!.wcaId}</strong>)
          </>
        ) : (
          '(todavía sin WCA ID)'
        )}
        . Vincúlala solo si es la tuya.
      </p>
      <p className="form-actions">
        <button
          type="button"
          className="btn-button"
          disabled={state === 'busy'}
          onClick={() => void confirm()}
        >
          Sí, es mi cuenta: vincular
        </button>
        <button
          type="button"
          className="btn-button btn-button--secondary"
          disabled={state === 'busy'}
          onClick={() => void reject()}
        >
          No es mi cuenta
        </button>
      </p>
    </div>
  );
}

function wcaErrorMessage(e: unknown): string {
  return e instanceof ApiRequestError && e.code && e.code in WCA_ERROR_MESSAGES
    ? WCA_ERROR_MESSAGES[e.code]!
    : describeRequestError(e);
}

type UnlinkValues = z.infer<typeof unlinkWcaSchema>;

/** Linked account that had a password before: unlink with a new password (the WCA ID goes too). */
function WcaUnlinkForm({ onDone }: { onDone: () => void }) {
  const {
    register,
    handleSubmit,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<UnlinkValues>({
    resolver: zodResolver(unlinkWcaSchema),
    defaultValues: { newPassword: '', confirm: '' },
  });
  const [banner, setBanner] = useState<string | null>(null);

  const onSubmit = handleSubmit(async (values) => {
    setBanner(null);
    try {
      await http.post('/api/me/wca/unlink', { newPassword: values.newPassword });
      http.resetCsrf(); // new password = new security stamp, the session was re-issued
      onDone();
    } catch (error) {
      if (handleUnauthorized(error)) return;
      if (error instanceof ApiRequestError && error.code && error.code in WCA_ERROR_MESSAGES) {
        setBanner(WCA_ERROR_MESSAGES[error.code]!);
        return;
      }
      setBanner(applyApiError(error, setError, ['newPassword']));
    }
  });

  return (
    <form
      method="post"
      className="form"
      onSubmit={onSubmit}
      noValidate
      aria-labelledby="wca-unlink-title"
    >
      <h4 id="wca-unlink-title">Desvincular la WCA</h4>
      <p>
        Si has vinculado una cuenta de la WCA que no es la tuya, o prefieres volver a entrar con tu
        correo, desvincúlala. Elige una contraseña nueva para entrar con tu correo. Quitaremos el
        WCA ID de tu ficha y cerraremos tus otras sesiones.
      </p>
      {banner && <Alert kind="error">{banner}</Alert>}
      <Field
        id="wca-unlink-new"
        label="Nueva contraseña"
        type="password"
        autoComplete="new-password"
        hint="Entre 12 y 128 caracteres."
        registration={register('newPassword')}
        error={errors.newPassword?.message}
      />
      <Field
        id="wca-unlink-confirm"
        label="Repite la nueva contraseña"
        type="password"
        autoComplete="new-password"
        registration={register('confirm')}
        error={errors.confirm?.message}
      />
      <SubmitButton busy={isSubmitting}>Desvincular la WCA</SubmitButton>
    </form>
  );
}

/** "Acceso" tab: confirm a pending link, the WCA status (with unlink), or the link form (password needed; removed afterwards). */
export function WcaAccess({ status }: { status: Resource<WcaStatus> }) {
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(() =>
    typeof window === 'undefined' ? null : wcaErrorFromSearch(window.location.search),
  );
  const [confirming, setConfirming] = useState(
    () => typeof window !== 'undefined' && isWcaLinkConfirm(window.location.search),
  );
  const [notice, setNotice] = useState<'linked' | 'unlinked' | null>(null);
  const data = status.data;
  if (!data || (!data.enabled && !data.linked)) return null;

  const link = async () => {
    setBusy(true);
    setError(null);
    try {
      const { redirectUrl } = await http.post<{ redirectUrl: string }>('/api/me/wca/link', {
        password,
      });
      if (!isWcaAuthorizeUrl(redirectUrl, window.location.origin)) throw new ApiRequestError(500);
      forgetHeaderBeforeWca();
      window.location.assign(redirectUrl);
    } catch (e) {
      setBusy(false);
      if (handleUnauthorized(e)) return;
      setError(wcaErrorMessage(e));
    }
  };

  const confirmView = confirming && !data.linked && (
    <WcaLinkConfirm
      onDone={(linked) => {
        setConfirming(false);
        if (linked) setNotice('linked');
        void status.reload();
      }}
    />
  );

  if (data.linked) {
    const who = data.wcaName ?? (data.wcaUserId ? `usuario n.º ${data.wcaUserId}` : null);
    return (
      <section className="account-section" aria-labelledby="wca-title">
        <h3 id="wca-title">Cuenta de la WCA</h3>
        {notice === 'linked' && <Alert kind="success">Has vinculado tu cuenta de la WCA.</Alert>}
        <p>
          Tu cuenta está vinculada a la cuenta de la WCA
          {who && (
            <>
              {' '}
              de <strong>{who}</strong>
            </>
          )}{' '}
          y entras con el botón «Entrar con la WCA».{' '}
          {data.wcaId ? (
            <>
              Tu WCA ID es{' '}
              <a href={wcaProfileUrl(data.wcaId)} target="_blank" rel="noopener noreferrer">
                <strong>{data.wcaId}</strong>
              </a>
              .
            </>
          ) : (
            'Todavía no tienes WCA ID: lo añadiremos solos cuando la WCA publique los resultados de tu primera competición.'
          )}
        </p>
        {data.canUnlink ? (
          <WcaUnlinkForm
            onDone={() => {
              setNotice('unlinked');
              void status.reload();
            }}
          />
        ) : (
          <p>
            Tu cuenta se creó con la WCA, así que no se puede desvincular. Si no es tu cuenta de la
            WCA, <a href="/contacto">escríbenos</a>.
          </p>
        )}
      </section>
    );
  }

  return (
    <section className="account-section" aria-labelledby="wca-title">
      <h3 id="wca-title">Vincular mi cuenta de la WCA</h3>
      {notice === 'unlinked' && (
        <Alert kind="success">
          Has desvinculado la WCA. Desde ahora entras con tu correo y la contraseña nueva.
        </Alert>
      )}
      {confirmView}
      {error && <Alert kind="error">{error}</Alert>}
      <p>
        Al vincularla, entrarás en esta web con tu cuenta de la WCA y tendremos tu WCA ID. Tu
        contraseña de esta web y la verificación en dos pasos se eliminarán y se cerrarán tus otras
        sesiones. Tu cuota y tu historial no cambian. Antes de vincularla te enseñaremos qué cuenta
        de la WCA nos ha llegado, para que compruebes que es la tuya.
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
