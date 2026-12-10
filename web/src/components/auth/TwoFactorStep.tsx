import { useState, type FormEvent } from 'react';
import { Alert, SubmitButton } from '../ui';
import { ApiRequestError, http } from '../../lib/client/http';
import { normalizeSecondFactorCode } from '../../lib/client/two-factor';

interface Props {
  ticket: string;
  /** Called after the API created the session. */
  onDone: () => Promise<void>;
  /** The ticket expired or the user wants to start again. */
  onBack: () => void;
  describe: (error: unknown) => string;
}

/** Second login step: the 6-digit code of the authenticator app, or a recovery code. */
export default function TwoFactorStep({ ticket, onDone, onBack, describe }: Props) {
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    const normalized = normalizeSecondFactorCode(code);
    if (normalized.length === 0) {
      setError(describe(new ApiRequestError(400, { code: 'code_required' })));
      return;
    }
    setBusy(true);
    setError(null);
    try {
      await http.post('/api/auth/login/2fa', { ticket, code: normalized });
      await onDone();
    } catch (e) {
      setError(describe(e));
      if (e instanceof ApiRequestError && e.code === 'invalid_ticket') onBack();
      setBusy(false);
    }
  };

  return (
    <form
      method="post"
      className="form"
      onSubmit={submit}
      noValidate
      aria-labelledby="login-2fa-title"
    >
      <h2 id="login-2fa-title">Verificación en dos pasos</h2>
      <p>
        Escribe el código de 6 cifras de tu aplicación de autenticación. Si no tienes el móvil, usa
        uno de tus códigos de recuperación (cada uno vale una sola vez).
      </p>
      {error && <Alert kind="error">{error}</Alert>}
      <div className="field">
        <label htmlFor="login-2fa-code">Código</label>
        <input
          id="login-2fa-code"
          name="code"
          type="text"
          inputMode="text"
          autoComplete="one-time-code"
          autoCapitalize="characters"
          spellCheck={false}
          maxLength={20}
          value={code}
          onChange={(e) => setCode(e.target.value)}
          autoFocus
        />
      </div>
      <SubmitButton busy={busy} busyLabel="Comprobando…">
        Continuar
      </SubmitButton>
      <div className="form-links">
        <button type="button" className="btn-button btn-button--secondary" onClick={onBack}>
          Volver
        </button>
      </div>
    </form>
  );
}
