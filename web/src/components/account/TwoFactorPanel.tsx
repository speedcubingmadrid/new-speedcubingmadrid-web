import { useMemo, useState, type FormEvent } from 'react';
import { buildQr } from '../../lib/client/qr';
import { Alert, SubmitButton } from '../ui';
import { describeRequestError } from '../../lib/client/errors';
import { http } from '../../lib/client/http';
import {
  formatRecoveryCode,
  formatSecret,
  normalizeSecondFactorCode,
  recoveryCodesText,
} from '../../lib/client/two-factor';
import type { RecoveryCodes, TwoFactorSetup, TwoFactorStatus } from '../../lib/client/types';
import { handleUnauthorized, useResource } from './hooks';

/** A plain label + input pair (these forms are tiny and have no schema). */
function Input({
  id,
  label,
  value,
  onChange,
  type = 'text',
  autoComplete,
  maxLength,
}: {
  id: string;
  label: string;
  value: string;
  onChange: (value: string) => void;
  type?: 'text' | 'password';
  autoComplete?: string;
  maxLength?: number;
}) {
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      <input
        id={id}
        type={type}
        value={value}
        autoComplete={autoComplete}
        maxLength={maxLength}
        spellCheck={false}
        onChange={(e) => onChange(e.target.value)}
      />
    </div>
  );
}

/** QR of the otpauth:// URI as inline SVG (black on white whatever the theme, so phones can scan it). */
function QrCode({ text }: { text: string }) {
  const qr = useMemo(() => buildQr(text), [text]);
  return (
    <svg
      className="totp-qr"
      role="img"
      aria-label="Código QR para añadir la cuenta a la aplicación de autenticación"
      viewBox={`0 0 ${qr.viewBox} ${qr.viewBox}`}
      width="220"
      height="220"
      shapeRendering="crispEdges"
    >
      <rect width={qr.viewBox} height={qr.viewBox} fill="#fff" />
      <path d={qr.path} fill="#000" />
    </svg>
  );
}

/** Recovery codes are shown exactly once: copy, download, and a confirmation that they were saved. */
function RecoveryCodesView({ codes, onSaved }: { codes: string[]; onSaved: () => void }) {
  const [copied, setCopied] = useState(false);
  const text = recoveryCodesText(codes);
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(text);
      setCopied(true);
    } catch {
      setCopied(false);
    }
  };
  const href = `data:text/plain;charset=utf-8,${encodeURIComponent(text)}`;
  return (
    <div role="group" aria-labelledby="rc-title">
      <h4 id="rc-title">Tus códigos de recuperación</h4>
      <Alert kind="info">
        Guárdalos ahora en un lugar seguro: no volveremos a mostrarlos. Cada código vale una sola
        vez y sirve para entrar si pierdes el móvil.
      </Alert>
      <ul className="recovery-codes">
        {codes.map((c) => (
          <li key={c}>
            <code>{formatRecoveryCode(c)}</code>
          </li>
        ))}
      </ul>
      <p>
        <button type="button" className="btn-button btn-button--secondary" onClick={copy}>
          {copied ? 'Copiados' : 'Copiar'}
        </button>{' '}
        <a className="btn-button btn-button--secondary" href={href} download="codigos-ams.txt">
          Descargar
        </a>
      </p>
      <p>
        <button type="button" className="btn-button" onClick={onSaved}>
          Ya los he guardado
        </button>
      </p>
    </div>
  );
}

/** Password + code form shared by "regenerate codes" and "disable". */
function PasswordAndCode({
  title,
  submitLabel,
  onSubmit,
  onCancel,
}: {
  title: string;
  submitLabel: string;
  onSubmit: (password: string, code: string) => Promise<void>;
  onCancel: () => void;
}) {
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setError(null);
    try {
      await onSubmit(password, normalizeSecondFactorCode(code));
    } catch (e) {
      if (!handleUnauthorized(e)) setError(describeRequestError(e));
      setBusy(false);
    }
  };

  return (
    <form method="post" className="form" onSubmit={submit} noValidate aria-label={title}>
      <h4>{title}</h4>
      {error && <Alert kind="error">{error}</Alert>}
      <Input
        id="tf-pass"
        label="Contraseña actual"
        type="password"
        autoComplete="current-password"
        value={password}
        onChange={setPassword}
      />
      <Input
        id="tf-code"
        label="Código de la aplicación o de recuperación"
        autoComplete="one-time-code"
        value={code}
        onChange={setCode}
        maxLength={20}
      />
      <SubmitButton busy={busy}>{submitLabel}</SubmitButton>{' '}
      <button type="button" className="btn-button btn-button--secondary" onClick={onCancel}>
        Cancelar
      </button>
    </form>
  );
}

type Step =
  | { kind: 'idle' }
  | { kind: 'password' }
  | { kind: 'scan'; setup: TwoFactorSetup }
  | { kind: 'codes'; codes: string[] }
  | { kind: 'regenerate' }
  | { kind: 'disable' };

/** Optional two-step verification (TOTP) for the "Acceso" tab. */
export default function TwoFactorPanel() {
  const status = useResource<TwoFactorStatus>('/api/me/2fa');
  const [step, setStep] = useState<Step>({ kind: 'idle' });
  const [banner, setBanner] = useState<string | null>(null);
  const [message, setMessage] = useState<string | null>(null);
  const [password, setPassword] = useState('');
  const [code, setCode] = useState('');
  const [busy, setBusy] = useState(false);

  const fail = (e: unknown) => {
    if (!handleUnauthorized(e)) setBanner(describeRequestError(e));
  };

  const reset = () => {
    setStep({ kind: 'idle' });
    setPassword('');
    setCode('');
    setBanner(null);
  };

  const start = async (event: FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setBanner(null);
    try {
      const setup = await http.post<TwoFactorSetup>('/api/me/2fa/setup', { password });
      setPassword('');
      setStep({ kind: 'scan', setup });
    } catch (e) {
      fail(e);
    } finally {
      setBusy(false);
    }
  };

  const confirm = async (event: FormEvent) => {
    event.preventDefault();
    setBusy(true);
    setBanner(null);
    try {
      const res = await http.post<RecoveryCodes>('/api/me/2fa/confirm', {
        code: normalizeSecondFactorCode(code),
      });
      setCode('');
      setStep({ kind: 'codes', codes: res.recoveryCodes });
      await status.reload();
    } catch (e) {
      fail(e);
    } finally {
      setBusy(false);
    }
  };

  const data = status.data;
  return (
    <section aria-labelledby="tf-title" className="account-section">
      <h3 id="tf-title">Verificación en dos pasos</h3>
      <p>
        Añade una segunda comprobación al iniciar sesión: un código de 6 cifras que genera una
        aplicación de autenticación en tu móvil (Google Authenticator, Aegis, 2FAS, Microsoft
        Authenticator…). Es opcional y la recomendamos especialmente a quienes son tutores o tutoras
        de menores.
      </p>
      {status.error && <Alert kind="error">{status.error}</Alert>}
      {banner && <Alert kind="error">{banner}</Alert>}
      {message && <Alert kind="success">{message}</Alert>}
      {status.loading && !data && <p role="status">Cargando…</p>}

      {data && !data.enabled && step.kind === 'idle' && (
        <p>
          <button
            type="button"
            className="btn-button"
            onClick={() => {
              setMessage(null);
              setStep({ kind: 'password' });
            }}
          >
            Activar la verificación en dos pasos
          </button>
        </p>
      )}

      {step.kind === 'password' && (
        <form
          method="post"
          className="form"
          onSubmit={start}
          noValidate
          aria-label="Activar la verificación en dos pasos"
        >
          <Input
            id="tf-start-pass"
            label="Contraseña actual"
            type="password"
            autoComplete="current-password"
            value={password}
            onChange={setPassword}
          />
          <SubmitButton busy={busy}>Continuar</SubmitButton>{' '}
          <button type="button" className="btn-button btn-button--secondary" onClick={reset}>
            Cancelar
          </button>
        </form>
      )}

      {step.kind === 'scan' && (
        <form
          method="post"
          className="form"
          onSubmit={confirm}
          noValidate
          aria-label="Confirmar el código"
        >
          <p>
            1. En tu aplicación de autenticación añade una cuenta nueva escaneando este código QR:
          </p>
          <QrCode text={step.setup.otpAuthUri} />
          <p>
            Si no puedes escanearlo, escribe esta clave a mano (o abre el enlace desde el móvil):
          </p>
          <p>
            <code className="totp-secret">{formatSecret(step.setup.secret)}</code>
          </p>
          <p>
            <a href={step.setup.otpAuthUri}>Abrir en la aplicación de autenticación</a>
          </p>
          <p>2. Escribe aquí el código de 6 cifras que muestra la aplicación:</p>
          <Input
            id="tf-confirm-code"
            label="Código"
            autoComplete="one-time-code"
            value={code}
            onChange={setCode}
            maxLength={10}
          />
          <SubmitButton busy={busy}>Activar</SubmitButton>{' '}
          <button type="button" className="btn-button btn-button--secondary" onClick={reset}>
            Cancelar
          </button>
        </form>
      )}

      {step.kind === 'codes' && (
        <RecoveryCodesView
          codes={step.codes}
          onSaved={() => {
            setMessage('Verificación en dos pasos activada.');
            reset();
          }}
        />
      )}

      {data?.enabled && step.kind === 'idle' && (
        <div>
          <Alert kind="success">
            La verificación en dos pasos está activada. Te quedan {data.recoveryCodesRemaining}{' '}
            códigos de recuperación sin usar.
          </Alert>
          <p>
            <button
              type="button"
              className="btn-button btn-button--secondary"
              onClick={() => {
                setMessage(null);
                setStep({ kind: 'regenerate' });
              }}
            >
              Generar códigos de recuperación nuevos
            </button>{' '}
            <button
              type="button"
              className="btn-button btn-button--danger"
              onClick={() => {
                setMessage(null);
                setStep({ kind: 'disable' });
              }}
            >
              Desactivar
            </button>
          </p>
        </div>
      )}

      {step.kind === 'regenerate' && (
        <PasswordAndCode
          title="Generar códigos de recuperación nuevos"
          submitLabel="Generar"
          onCancel={reset}
          onSubmit={async (pass, c) => {
            const res = await http.post<RecoveryCodes>('/api/me/2fa/recovery-codes', {
              password: pass,
              code: c,
            });
            setBanner(null);
            setStep({ kind: 'codes', codes: res.recoveryCodes });
            await status.reload();
          }}
        />
      )}

      {step.kind === 'disable' && (
        <PasswordAndCode
          title="Desactivar la verificación en dos pasos"
          submitLabel="Desactivar"
          onCancel={reset}
          onSubmit={async (pass, c) => {
            await http.post('/api/me/2fa/disable', { password: pass, code: c });
            setMessage('Verificación en dos pasos desactivada.');
            reset();
            await status.reload();
          }}
        />
      )}
    </section>
  );
}
