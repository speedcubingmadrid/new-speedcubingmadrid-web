import { zodResolver } from '@hookform/resolvers/zod';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import type { z } from 'zod';
import { applyApiError } from '../form-utils';
import { Alert, Field, SubmitButton } from '../ui';
import { describeRequestError } from '../../lib/client/errors';
import { guardianError } from '../../lib/client/guardians';
import { ageBand } from '../../lib/client/registration';
import { ApiRequestError, http } from '../../lib/client/http';
import { accountSchema } from '../../lib/client/schemas';
import type { Me } from '../../lib/client/types';
import { handleUnauthorized } from './hooks';

type Values = z.infer<typeof accountSchema>;

/** "No me ha llegado": a new confirmation link to the login e-mail (the API allows one every couple of minutes). */
function ResendConfirmation() {
  const [state, setState] = useState<'idle' | 'busy' | 'sent'>('idle');
  const [error, setError] = useState<string | null>(null);
  const resend = async () => {
    setState('busy');
    setError(null);
    try {
      await http.post('/api/me/resend-confirmation');
      setState('sent');
    } catch (e) {
      if (handleUnauthorized(e)) return;
      setError(describeRequestError(e));
      setState('idle');
    }
  };

  if (state === 'sent') {
    return (
      <Alert kind="success">
        Te hemos enviado un nuevo correo de confirmación. Mira también en la carpeta de spam. El
        enlace anterior ya no sirve.
      </Alert>
    );
  }

  return (
    <div>
      {error && <Alert kind="error">{error}</Alert>}
      <button
        type="button"
        className="btn-button btn-button--secondary"
        disabled={state === 'busy'}
        onClick={() => void resend()}
      >
        {state === 'busy' ? 'Enviando…' : 'Reenviar el correo de confirmación'}
      </button>
    </div>
  );
}

/**
 * "Tengo hijos" (own account, adults): shows the "Hijos y tutores" tab, where the person creates and manages the accounts of
 * its children. Saved as soon as it changes; it cannot be cleared while the person tutors someone.
 */
function HasChildrenField({ me, onChange }: { me: Me; onChange: (me: Me) => void }) {
  const [checked, setChecked] = useState(me.hasChildren === true);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  // Shown changed at once; put back if the save fails.
  const toggle = async (value: boolean) => {
    setChecked(value);
    setBusy(true);
    setError(null);
    try {
      await http.put('/api/me/has-children', { hasChildren: value });
      onChange({ ...me, hasChildren: value });
    } catch (e) {
      setChecked(!value);
      if (!handleUnauthorized(e)) {
        setError(
          e instanceof ApiRequestError
            ? guardianError(e.code, describeRequestError(e))
            : describeRequestError(e),
        );
      }
    }
    setBusy(false);
  };

  return (
    <div className="field field--check" data-testid="has-children">
      <input
        id="acc-has-children"
        type="checkbox"
        aria-describedby={
          error ? 'acc-has-children-hint acc-has-children-error' : 'acc-has-children-hint'
        }
        aria-invalid={error ? true : undefined}
        checked={checked}
        disabled={busy}
        onChange={(e) => void toggle(e.target.checked)}
      />
      <label htmlFor="acc-has-children">Tengo hijos o hijas menores de edad</label>
      <p className="field__hint" id="acc-has-children-hint">
        Activa la pestaña «Hijos y tutores», donde puedes crear sus cuentas, gestionarlas y hacerles
        socios.
      </p>
      {error && (
        <p className="field__error" id="acc-has-children-error" role="alert">
          {error}
        </p>
      )}
    </div>
  );
}

export default function DataPanel({ me, onChange }: { me: Me; onChange: (me: Me) => void }) {
  const {
    register,
    handleSubmit,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<Values>({
    resolver: zodResolver(accountSchema),
    defaultValues: {
      firstName: me.firstName,
      lastName: me.lastName,
      contactEmail: me.contactEmail ?? '',
    },
  });
  const [banner, setBanner] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);

  const onSubmit = handleSubmit(async (values) => {
    setBanner(null);
    setSaved(false);
    try {
      const updated = await http.put<Me>('/api/me/account', {
        firstName: values.firstName,
        lastName: values.lastName,
        contactEmail: values.contactEmail === '' ? null : values.contactEmail,
      });
      onChange(updated);
      setSaved(true);
    } catch (error) {
      if (handleUnauthorized(error)) return;
      setBanner(applyApiError(error, setError, ['firstName', 'lastName', 'contactEmail']));
    }
  });

  return (
    <section className="account-section" aria-labelledby="datos-title">
      <h2 id="datos-title">Datos</h2>
      <dl className="readonly-list">
        <dt>Nombre de usuario</dt>
        <dd>{me.username}</dd>
        <dt>Correo de acceso</dt>
        {me.hasOwnAccess === false ? (
          <dd>Sin acceso propio: la cuenta la gestionan sus tutores.</dd>
        ) : (
          <dd>
            {me.loginEmail}{' '}
            {me.emailConfirmed ? '(confirmado)' : '(sin confirmar: revisa tu correo)'}
            {!me.emailConfirmed && !me.actor && <ResendConfirmation />}
          </dd>
        )}
        {me.birthDate && (
          <>
            <dt>Fecha de nacimiento</dt>
            <dd>{me.birthDate}</dd>
          </>
        )}
      </dl>
      <p>
        {me.actor
          ? 'El nombre de usuario no se puede cambiar. El acceso propio se gestiona en Hijos y tutores.'
          : 'El nombre de usuario no se puede cambiar. El correo de acceso se cambia en la pestaña Acceso.'}
      </p>
      <form method="post" className="form" onSubmit={onSubmit} noValidate>
        {banner && <Alert kind="error">{banner}</Alert>}
        {saved && <Alert kind="success">Datos guardados.</Alert>}
        <Field
          id="acc-first"
          label="Nombre"
          autoComplete="given-name"
          registration={register('firstName')}
          error={errors.firstName?.message}
        />
        <Field
          id="acc-last"
          label="Apellidos"
          autoComplete="family-name"
          registration={register('lastName')}
          error={errors.lastName?.message}
        />
        <Field
          id="acc-contact"
          label="Correo de contacto"
          type="email"
          autoComplete="email"
          hint="Donde te escribe la asociación. Puede ser distinto del correo de acceso; si lo dejas vacío usamos el de acceso."
          registration={register('contactEmail')}
          error={errors.contactEmail?.message}
        />
        <SubmitButton busy={isSubmitting} busyLabel="Guardando…">
          Guardar
        </SubmitButton>
      </form>
      {!me.actor && ageBand(me.birthDate ?? '')?.isMinor !== true && (
        <HasChildrenField me={me} onChange={onChange} />
      )}
    </section>
  );
}
