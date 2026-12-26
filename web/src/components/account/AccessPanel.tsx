import { zodResolver } from '@hookform/resolvers/zod';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import type { z } from 'zod';
import { applyApiError } from '../form-utils';
import { Alert, Field, SubmitButton } from '../ui';
import { describeRequestError } from '../../lib/client/errors';
import { describeUserAgent, formatDateTime } from '../../lib/client/format';
import { http } from '../../lib/client/http';
import { signOut } from '../../lib/client/sign-out';
import { changeEmailSchema, changePasswordSchema } from '../../lib/client/schemas';
import type { SessionInfo } from '../../lib/client/types';
import { handleUnauthorized, useResource } from './hooks';
import TwoFactorPanel from './TwoFactorPanel';
import { WcaAccess } from './WcaPanel';
import type { WcaStatus } from '../../lib/client/wca';

type EmailValues = z.infer<typeof changeEmailSchema>;
type PasswordValues = z.infer<typeof changePasswordSchema>;

function ChangeEmailForm() {
  const {
    register,
    handleSubmit,
    setError,
    reset,
    formState: { errors, isSubmitting },
  } = useForm<EmailValues>({
    resolver: zodResolver(changeEmailSchema),
    defaultValues: { newEmail: '', password: '' },
  });
  const [banner, setBanner] = useState<string | null>(null);
  const [sent, setSent] = useState(false);

  const onSubmit = handleSubmit(async (values) => {
    setBanner(null);
    setSent(false);
    try {
      await http.put('/api/me/email', values);
      setSent(true);
      reset();
    } catch (error) {
      if (handleUnauthorized(error)) return;
      setBanner(applyApiError(error, setError, ['newEmail', 'password']));
    }
  });

  return (
    <form
      method="post"
      className="form"
      onSubmit={onSubmit}
      noValidate
      aria-labelledby="chg-email-title"
    >
      <h3 id="chg-email-title">Cambiar el correo de acceso</h3>
      {banner && <Alert kind="error">{banner}</Alert>}
      {sent && (
        <Alert kind="success">
          Te hemos enviado un enlace de confirmación a la nueva dirección. El cambio se aplicará
          cuando lo abras. También avisamos a tu dirección actual.
        </Alert>
      )}
      <Field
        id="chg-email-new"
        label="Nuevo correo"
        type="email"
        autoComplete="email"
        registration={register('newEmail')}
        error={errors.newEmail?.message}
      />
      <Field
        id="chg-email-pass"
        label="Contraseña actual"
        type="password"
        autoComplete="current-password"
        registration={register('password')}
        error={errors.password?.message}
      />
      <SubmitButton busy={isSubmitting}>Enviar enlace de confirmación</SubmitButton>
    </form>
  );
}

function ChangePasswordForm() {
  const {
    register,
    handleSubmit,
    setError,
    reset,
    formState: { errors, isSubmitting },
  } = useForm<PasswordValues>({
    resolver: zodResolver(changePasswordSchema),
    defaultValues: { currentPassword: '', newPassword: '', confirm: '' },
  });
  const [banner, setBanner] = useState<string | null>(null);
  const [done, setDone] = useState(false);

  const onSubmit = handleSubmit(async (values) => {
    setBanner(null);
    setDone(false);
    try {
      await http.put('/api/me/password', {
        currentPassword: values.currentPassword,
        newPassword: values.newPassword,
      });
      setDone(true);
      reset();
    } catch (error) {
      if (handleUnauthorized(error)) return;
      setBanner(applyApiError(error, setError, ['currentPassword', 'newPassword']));
    }
  });

  return (
    <form
      method="post"
      className="form"
      onSubmit={onSubmit}
      noValidate
      aria-labelledby="chg-pass-title"
    >
      <h3 id="chg-pass-title">Cambiar la contraseña</h3>
      {banner && <Alert kind="error">{banner}</Alert>}
      {done && (
        <Alert kind="success">
          Contraseña cambiada. Hemos cerrado la sesión en tus otros dispositivos.
        </Alert>
      )}
      <Field
        id="chg-pass-current"
        label="Contraseña actual"
        type="password"
        autoComplete="current-password"
        registration={register('currentPassword')}
        error={errors.currentPassword?.message}
      />
      <Field
        id="chg-pass-new"
        label="Nueva contraseña"
        type="password"
        autoComplete="new-password"
        hint="Entre 12 y 128 caracteres."
        registration={register('newPassword')}
        error={errors.newPassword?.message}
      />
      <Field
        id="chg-pass-confirm"
        label="Repite la nueva contraseña"
        type="password"
        autoComplete="new-password"
        registration={register('confirm')}
        error={errors.confirm?.message}
      />
      <SubmitButton busy={isSubmitting}>Cambiar contraseña</SubmitButton>
    </form>
  );
}

function Sessions() {
  const sessions = useResource<SessionInfo[]>('/api/me/sessions');
  const [banner, setBanner] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const run = async (action: () => Promise<unknown>, thenLogin = false) => {
    setBanner(null);
    setBusy(true);
    try {
      await action();
      if (thenLogin) {
        http.resetCsrf();
        window.location.assign('/acceder');
        return;
      }
      await sessions.reload();
    } catch (error) {
      if (!handleUnauthorized(error)) setBanner(describeRequestError(error));
    } finally {
      setBusy(false);
    }
  };

  const list = sessions.data ?? [];
  return (
    <section aria-labelledby="sessions-title" className="account-section">
      <h3 id="sessions-title">Sesiones abiertas</h3>
      {sessions.error && <Alert kind="error">{sessions.error}</Alert>}
      {banner && <Alert kind="error">{banner}</Alert>}
      {sessions.loading && !sessions.data && <p role="status">Cargando sesiones…</p>}
      <ul className="session-list">
        {list.map((s) => (
          <li key={s.id}>
            <span>
              <strong>{describeUserAgent(s.userAgent)}</strong>
              {s.current && ' (Este dispositivo)'}
              <br />
              <small>Última actividad: {formatDateTime(s.lastSeenAt)}</small>
            </span>
            <button
              type="button"
              className="btn-button btn-button--secondary"
              disabled={busy}
              onClick={() => run(() => http.del(`/api/me/sessions/${s.id}`), s.current)}
            >
              Cerrar sesión
            </button>
          </li>
        ))}
      </ul>
      {list.some((s) => !s.current) && (
        <p>
          <button
            type="button"
            className="btn-button btn-button--danger"
            disabled={busy}
            onClick={() => run(() => http.del('/api/me/sessions'))}
          >
            Cerrar todas las demás sesiones
          </button>
        </p>
      )}
    </section>
  );
}

export default function AccessPanel() {
  const [error, setError] = useState<string | null>(null);
  const wca = useResource<WcaStatus>('/api/me/wca');
  // Accounts linked to the WCA have no password here: no e-mail/password change and no 2FA (the WCA protects the sign-in).
  const wcaOnly = wca.data?.linked === true && !wca.data.hasPassword;
  const logout = async () => {
    setError(null);
    try {
      await signOut({
        post: () => http.post('/api/auth/logout'),
        reset: () => http.resetCsrf(),
        navigate: (url) => window.location.assign(url),
      });
    } catch (e) {
      setError(describeRequestError(e));
    }
  };

  return (
    <section className="account-section" aria-labelledby="acceso-title">
      <h2 id="acceso-title">Acceso</h2>
      <WcaAccess status={wca} />
      {(wca.data ?? wca.error) && !wcaOnly && (
        <>
          <ChangeEmailForm />
          <ChangePasswordForm />
          <TwoFactorPanel />
        </>
      )}
      <Sessions />
      <div>
        {error && <Alert kind="error">{error}</Alert>}
        <button type="button" className="btn-button btn-button--secondary" onClick={logout}>
          Cerrar sesión en este dispositivo
        </button>
      </div>
    </section>
  );
}
