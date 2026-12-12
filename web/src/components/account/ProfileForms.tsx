import { zodResolver } from '@hookform/resolvers/zod';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import type { z } from 'zod';
import { applyApiError } from '../form-utils';
import { Alert, Field, SubmitButton } from '../ui';
import { describeRequestError } from '../../lib/client/errors';
import { http } from '../../lib/client/http';
import { guardianSchema, profileSchema } from '../../lib/client/schemas';
import type { Profile } from '../../lib/client/types';
import { handleUnauthorized } from './hooks';

type ProfileValues = z.infer<typeof profileSchema>;
type GuardianValues = z.infer<typeof guardianSchema>;

const orNull = (value: string) => (value.trim() === '' ? null : value.trim());

export function ProfileForm({ profile, onSaved }: { profile: Profile; onSaved: () => void }) {
  const {
    register,
    handleSubmit,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<ProfileValues>({
    resolver: zodResolver(profileSchema),
    defaultValues: {
      birthDate: profile.birthDate ?? '',
      nif: profile.nif ?? '',
      phone: profile.phone ?? '',
    },
  });
  const [banner, setBanner] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);
  // The birth date can be set once (server answers `birth_date_locked` afterwards).
  const birthLocked = profile.birthDate !== null;
  const today = new Date().toISOString().slice(0, 10);

  const onSubmit = handleSubmit(async (values) => {
    setBanner(null);
    setSaved(false);
    try {
      await http.put('/api/me/profile', {
        nif: orNull(values.nif),
        phone: orNull(values.phone),
        ...(birthLocked ? {} : { birthDate: values.birthDate }),
      });
      setSaved(true);
      onSaved();
    } catch (error) {
      if (handleUnauthorized(error)) return;
      setBanner(applyApiError(error, setError, ['birthDate', 'nif', 'phone']));
    }
  });

  return (
    <form
      method="post"
      className="form"
      onSubmit={onSubmit}
      noValidate
      aria-labelledby="profile-title"
    >
      <h3 id="profile-title">Datos personales</h3>
      {banner && <Alert kind="error">{banner}</Alert>}
      {saved && <Alert kind="success">Datos guardados.</Alert>}
      <Field
        id="prof-birth"
        label="Fecha de nacimiento"
        type="date"
        autoComplete="bday"
        readOnly={birthLocked}
        max={today}
        min="1900-01-01"
        hint={
          birthLocked
            ? 'No se puede cambiar. Si es un error, escríbenos desde la página de contacto.'
            : 'Revísala bien: una vez guardada no se puede cambiar.'
        }
        registration={register('birthDate')}
        error={errors.birthDate?.message}
      />
      <Field
        id="prof-nif"
        label="NIF / NIE"
        autoComplete="off"
        hint={
          profile.isMinor
            ? 'Opcional para menores de edad.'
            : 'Obligatorio para mayores de edad. Solo lo usamos para la gestión de la asociación.'
        }
        registration={register('nif')}
        error={errors.nif?.message}
      />
      <Field
        id="prof-phone"
        label="Teléfono"
        type="tel"
        autoComplete="tel"
        inputMode="tel"
        registration={register('phone')}
        error={errors.phone?.message}
      />
      <SubmitButton busy={isSubmitting} busyLabel="Guardando…">
        Guardar
      </SubmitButton>
    </form>
  );
}

export function GuardianForm({ profile, onSaved }: { profile: Profile; onSaved: () => void }) {
  const {
    register,
    handleSubmit,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<GuardianValues>({
    resolver: zodResolver(guardianSchema),
    defaultValues: {
      fullName: profile.guardian?.fullName ?? '',
      nif: profile.guardian?.nif ?? '',
      email: profile.guardian?.email ?? '',
      phone: profile.guardian?.phone ?? '',
    },
  });
  const [banner, setBanner] = useState<string | null>(null);
  const [saved, setSaved] = useState(false);

  const onSubmit = handleSubmit(async (values) => {
    setBanner(null);
    setSaved(false);
    try {
      await http.put('/api/me/guardian-data', {
        fullName: values.fullName,
        nif: orNull(values.nif),
        email: values.email,
        phone: orNull(values.phone),
      });
      setSaved(true);
      onSaved();
    } catch (error) {
      if (handleUnauthorized(error)) return;
      setBanner(applyApiError(error, setError, ['fullName', 'nif', 'email', 'phone']));
    }
  });

  return (
    <form
      method="post"
      className="form"
      onSubmit={onSubmit}
      noValidate
      aria-labelledby="guardian-title"
    >
      <h3 id="guardian-title">Datos del tutor o tutora</h3>
      <p>
        {profile.isUnder14
          ? 'Al ser menor de 14 años, tu tutor o tutora da los consentimientos. En la asamblea se tiene voz desde los 14 años y voto desde los 18.'
          : 'Al ser menor de 18 años necesitamos los datos de tu tutor o tutora.'}
      </p>
      {banner && <Alert kind="error">{banner}</Alert>}
      {saved && <Alert kind="success">Datos guardados.</Alert>}
      <Field
        id="guard-name"
        label="Nombre completo"
        autoComplete="off"
        registration={register('fullName')}
        error={errors.fullName?.message}
      />
      <Field
        id="guard-nif"
        label="NIF / NIE"
        autoComplete="off"
        registration={register('nif')}
        error={errors.nif?.message}
      />
      <Field
        id="guard-email"
        label="Correo electrónico"
        type="email"
        autoComplete="off"
        registration={register('email')}
        error={errors.email?.message}
      />
      <Field
        id="guard-phone"
        label="Teléfono"
        type="tel"
        autoComplete="off"
        inputMode="tel"
        registration={register('phone')}
        error={errors.phone?.message}
      />
      <SubmitButton busy={isSubmitting} busyLabel="Guardando…">
        Guardar datos del tutor
      </SubmitButton>
    </form>
  );
}

/** Shown after turning 18: keep or delete the guardian data. */
export function GuardianDecision({ onDone }: { onDone: () => void }) {
  const [busy, setBusy] = useState(false);
  const [banner, setBanner] = useState<string | null>(null);

  const run = async (action: () => Promise<unknown>) => {
    setBanner(null);
    setBusy(true);
    try {
      await action();
      onDone();
    } catch (error) {
      if (!handleUnauthorized(error)) setBanner(describeRequestError(error));
    } finally {
      setBusy(false);
    }
  };

  return (
    <section aria-labelledby="decision-title" className="alert">
      <h3 id="decision-title">Ya eres mayor de edad</h3>
      <p>¿Quieres conservar los datos de tu tutor o tutora o prefieres que los borremos?</p>
      {banner && <Alert kind="error">{banner}</Alert>}
      <p>
        <button
          type="button"
          className="btn-button"
          disabled={busy}
          onClick={() => run(() => http.post('/api/me/guardian-data/keep'))}
        >
          Conservarlos
        </button>{' '}
        <button
          type="button"
          className="btn-button btn-button--danger"
          disabled={busy}
          onClick={() => run(() => http.del('/api/me/guardian-data'))}
        >
          Borrarlos
        </button>
      </p>
    </section>
  );
}
