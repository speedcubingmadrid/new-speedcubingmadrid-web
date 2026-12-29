import { zodResolver } from '@hookform/resolvers/zod';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import type { z } from 'zod';
import { AltchaField } from '../AltchaField';
import { applyApiError } from '../form-utils';
import { Alert, Field, SubmitButton } from '../ui';
import { ERROR_MESSAGES, describeRequestError } from '../../lib/client/errors';
import { ApiRequestError, http } from '../../lib/client/http';
import { needsAttention } from '../../lib/client/profile-steps';
import { postLoginTarget, readReturnUrl, sameOriginHref } from '../../lib/client/return-url';
import { loginSchema } from '../../lib/client/schemas';
import { isTwoFactorRequired } from '../../lib/client/two-factor';
import type { LoginResult, Profile } from '../../lib/client/types';
import {
  forgetHeaderBeforeWca,
  looksLikeWcaId,
  wcaErrorFromSearch,
  wcaStartUrl,
} from '../../lib/client/wca';
import TwoFactorStep from './TwoFactorStep';
import WcaButton, { useWcaEnabled } from './WcaButton';

type Values = z.infer<typeof loginSchema>;

/** After a finished login: new antiforgery token, then the page the user was heading to. */
async function finishLogin(): Promise<void> {
  http.resetCsrf(); // the antiforgery token is bound to the user
  // Without an explicit returnUrl, an incomplete profile goes to the completion page (docs/functional/accounts.md).
  let attention: boolean | null = null;
  try {
    attention = needsAttention(await http.get<Profile>('/api/me/profile'));
  } catch {
    /* best effort: fall back to /cuenta */
  }
  window.location.assign(sameOriginHref(postLoginTarget(window.location.search, attention)));
}

export default function LoginForm() {
  const {
    register,
    handleSubmit,
    getValues,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<Values>({
    resolver: zodResolver(loginSchema),
    defaultValues: { email: '', password: '', rememberMe: false },
  });
  const [banner, setBanner] = useState<string | null>(null);
  // The API asks for ALTCHA after the 3rd failure (`altchaRequired: true` on the 401, or `altcha_required`).
  const [altchaRequired, setAltchaRequired] = useState(false);
  const [altcha, setAltcha] = useState<string | null>(null);
  const [altchaKey, setAltchaKey] = useState(0);
  // Second step (accounts with two-step verification): the ticket proves the password was right.
  const [ticket, setTicket] = useState<string | null>(null);
  // Account deactivated for inactivity: the right password was given; offer a new reactivation e-mail.
  const [inactive, setInactive] = useState<{ email: string; password: string } | null>(null);
  const [resend, setResend] = useState<'idle' | 'busy' | 'sent'>('idle');
  const wcaEnabled = useWcaEnabled();
  // Read in the browser only (the page is server-rendered; `window` does not exist there).
  const [wcaReturnUrl] = useState(() =>
    typeof window === 'undefined' ? null : readReturnUrl(window.location.search),
  );
  // Error of a WCA sign-in that came back here (?wca_error=...).
  const [wcaError] = useState(() =>
    typeof window === 'undefined' ? null : wcaErrorFromSearch(window.location.search),
  );

  const onSubmit = handleSubmit(async (values) => {
    setBanner(null);
    setInactive(null);
    setResend('idle');
    if (altchaRequired && !altcha) {
      setBanner(ERROR_MESSAGES.altcha_pending!);
      return;
    }
    const returnUrl = readReturnUrl(window.location.search);
    try {
      const result = await http.post<LoginResult>('/api/auth/login', {
        email: values.email,
        password: values.password,
        rememberMe: values.rememberMe,
        altcha: altchaRequired ? altcha : null,
        returnUrl,
      });
      if (isTwoFactorRequired(result)) {
        setTicket(result.ticket);
        return;
      }
      await finishLogin();
    } catch (error) {
      if (
        error instanceof ApiRequestError &&
        (error.altchaRequired || error.code === 'altcha_required')
      ) {
        setAltchaRequired(true);
      }
      setAltchaKey((n) => n + 1); // a solution is single use
      if (error instanceof ApiRequestError && error.code === 'account_inactive') {
        setInactive({ email: values.email, password: values.password });
        return;
      }
      const message = applyApiError(error, setError, ['email', 'password']);
      // Accounts linked to the WCA have no password: the generic answer points to the WCA button.
      setBanner(
        message &&
          wcaEnabled &&
          error instanceof ApiRequestError &&
          error.code === 'invalid_credentials'
          ? `${message} Si tu cuenta está vinculada a la WCA, entra con «Entrar con la WCA».`
          : message,
      );
    }
  });

  const resendActivation = async () => {
    if (!inactive) return;
    setResend('busy');
    setBanner(null);
    try {
      await http.post('/api/auth/reactivation/resend', inactive);
      setResend('sent');
    } catch (error) {
      setResend('idle');
      setBanner(describeRequestError(error));
    }
  };

  if (ticket) {
    return (
      <TwoFactorStep
        ticket={ticket}
        onDone={finishLogin}
        onBack={() => {
          setTicket(null);
          setAltchaKey((n) => n + 1);
        }}
        describe={describeRequestError}
      />
    );
  }

  return (
    <form
      method="post"
      className="form"
      onSubmit={(event) => {
        // A WCA ID in the e-mail field: the person wants to enter with the WCA (no lookup on our side).
        if (wcaEnabled && looksLikeWcaId(getValues('email'))) {
          event.preventDefault();
          forgetHeaderBeforeWca();
          window.location.assign(wcaStartUrl(readReturnUrl(window.location.search)));
          return;
        }
        void onSubmit(event);
      }}
      noValidate
    >
      {wcaError && <Alert kind="error">{wcaError}</Alert>}
      {banner && <Alert kind="error">{banner}</Alert>}
      <WcaButton enabled={wcaEnabled} returnUrl={wcaReturnUrl} />
      {wcaEnabled && <p className="form-separator">o con tu correo y contraseña</p>}
      {inactive && (
        <div>
          <Alert kind="info">{ERROR_MESSAGES.account_inactive}</Alert>
          {resend === 'sent' ? (
            <Alert kind="success">
              Te hemos enviado un nuevo correo de activación. Si no lo ves, mira en la carpeta de
              correo no deseado.
            </Alert>
          ) : (
            <button
              type="button"
              className="btn btn--secondary"
              onClick={() => void resendActivation()}
              disabled={resend === 'busy'}
            >
              {resend === 'busy' ? 'Enviando…' : 'Reenviar el correo de activación'}
            </button>
          )}
        </div>
      )}
      <Field
        id="login-email"
        label={wcaEnabled ? 'Correo electrónico (o tu WCA ID)' : 'Correo electrónico'}
        type={wcaEnabled ? 'text' : 'email'}
        autoComplete="username"
        registration={register('email')}
        error={errors.email?.message}
      />
      <Field
        id="login-password"
        label="Contraseña"
        type="password"
        autoComplete="current-password"
        registration={register('password')}
        error={errors.password?.message}
      />
      <Field
        id="login-remember"
        label="Mantener la sesión iniciada"
        type="checkbox"
        registration={register('rememberMe')}
      />
      {altchaRequired && <AltchaField onChange={setAltcha} resetKey={altchaKey} />}
      <SubmitButton busy={isSubmitting} busyLabel="Entrando…">
        Entrar
      </SubmitButton>
      <div className="form-links">
        <a href="/recuperar">¿Has olvidado tu contraseña?</a>
        <a href="/registro">Crear una cuenta</a>
      </div>
    </form>
  );
}
