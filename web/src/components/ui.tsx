import type { ReactNode } from 'react';
import type { UseFormRegisterReturn } from 'react-hook-form';
import '../styles/forms.css';
import { messageForCode } from '../lib/client/errors';

interface FieldProps {
  id: string;
  label: ReactNode;
  registration: UseFormRegisterReturn;
  /** Error code (client zod message or server code); rendered through `messageForCode`. */
  error?: string | undefined;
  hint?: ReactNode;
  type?: 'text' | 'email' | 'password' | 'date' | 'tel' | 'textarea' | 'checkbox';
  autoComplete?: string;
  inputMode?: 'text' | 'email' | 'tel' | 'numeric';
  readOnly?: boolean;
  /** `min`/`max` for date inputs (`yyyy-MM-dd`). */
  min?: string;
  max?: string;
  /** Extra text under the control (e.g. a character counter), linked with aria-describedby. */
  footer?: ReactNode;
  children?: ReactNode;
  maxLength?: number;
}

/** Label + control + hint + error, wired with aria-describedby / aria-invalid. */
export function Field({
  id,
  label,
  registration,
  error,
  hint,
  type = 'text',
  autoComplete,
  inputMode,
  footer,
  children,
  maxLength,
  readOnly,
  min,
  max,
}: FieldProps) {
  const hintId = `${id}-hint`;
  const errorId = `${id}-error`;
  const footerId = `${id}-footer`;
  const describedBy =
    [hint ? hintId : null, footer ? footerId : null, error ? errorId : null]
      .filter(Boolean)
      .join(' ') || undefined;
  const common = {
    id,
    'aria-invalid': error ? true : undefined,
    'aria-describedby': describedBy,
    ...registration,
  } as const;

  let control: ReactNode;
  if (type === 'textarea') control = <textarea {...common} maxLength={maxLength} />;
  else if (children) control = <select {...common}>{children}</select>;
  else
    control = (
      <input
        {...common}
        type={type}
        autoComplete={autoComplete}
        inputMode={inputMode}
        maxLength={maxLength}
        readOnly={readOnly}
        min={min}
        max={max}
      />
    );

  const message = error ? (
    <p className="field__error" id={errorId}>
      {messageForCode(error)}
    </p>
  ) : null;
  const hintNode = hint ? (
    <p className="field__hint" id={hintId}>
      {hint}
    </p>
  ) : null;

  if (type === 'checkbox') {
    return (
      <div className="field field--check">
        {control}
        <label htmlFor={id}>{label}</label>
        {hintNode}
        {message}
      </div>
    );
  }
  return (
    <div className="field">
      <label htmlFor={id}>{label}</label>
      {hintNode}
      {control}
      {footer ? (
        <p className="field__counter" id={footerId}>
          {footer}
        </p>
      ) : null}
      {message}
    </div>
  );
}

export function Alert({
  kind,
  children,
}: {
  kind: 'error' | 'success' | 'info';
  children: ReactNode;
}) {
  return (
    <div
      className={`alert${kind === 'info' ? '' : ` alert--${kind}`}`}
      role={kind === 'error' ? 'alert' : 'status'}
    >
      {children}
    </div>
  );
}

export function SubmitButton({
  busy,
  children,
  busyLabel = 'Enviando…',
}: {
  busy: boolean;
  children: ReactNode;
  busyLabel?: string;
}) {
  return (
    <button type="submit" disabled={busy} aria-disabled={busy}>
      {busy ? busyLabel : children}
    </button>
  );
}
