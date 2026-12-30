import { zodResolver } from '@hookform/resolvers/zod';
import { useEffect, useState } from 'react';
import { useForm } from 'react-hook-form';
import type { z } from 'zod';
import { applyApiError } from '../form-utils';
import { Alert, Field, SubmitButton } from '../ui';
import { describeRequestError } from '../../lib/client/errors';
import { guardianError } from '../../lib/client/guardians';
import { ApiRequestError, http } from '../../lib/client/http';
import { ownAccessSchema } from '../../lib/client/schemas';

type Values = z.infer<typeof ownAccessSchema>;

function errorText(error: unknown): string {
  return error instanceof ApiRequestError
    ? guardianError(error.code, describeRequestError(error))
    : describeRequestError(error);
}

/**
 * `/acceso-propio?token=`: a child whose guardian sent the own-access link chooses a password. The account gets a
 * sign-in with that e-mail and the child is signed in straight away.
 */
export default function OwnAccessForm({ token }: { token: string }) {
  const [email, setEmail] = useState<string | null>(null);
  const [invalid, setInvalid] = useState<string | null>(
    token ? null : 'Falta el enlace. Abre de nuevo el enlace del correo.',
  );
  const {
    register,
    handleSubmit,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<Values>({
    resolver: zodResolver(ownAccessSchema),
    defaultValues: { password: '', confirm: '' },
  });
  const [banner, setBanner] = useState<string | null>(null);

  useEffect(() => {
    if (!token) return;
    let active = true;
    http
      .get<{ email: string }>(`/api/auth/ward-access?token=${encodeURIComponent(token)}`)
      .then((info) => active && setEmail(info.email))
      .catch((e: unknown) => active && setInvalid(errorText(e)));
    return () => {
      active = false;
    };
  }, [token]);

  const onSubmit = handleSubmit(async (values) => {
    setBanner(null);
    try {
      await http.post('/api/auth/ward-access', { token, password: values.password });
      http.resetCsrf(); // signed in now: new session, new antiforgery token, header state forgotten
      window.location.assign('/cuenta');
    } catch (error) {
      if (error instanceof ApiRequestError && error.code) {
        setBanner(errorText(error));
        return;
      }
      setBanner(applyApiError(error, setError, ['password']));
    }
  });

  if (invalid) {
    return (
      <div>
        <Alert kind="error">{invalid}</Alert>
        <p>Pide a tu madre, padre o tutor que te envíe un enlace nuevo desde su cuenta.</p>
      </div>
    );
  }
  if (!email) return <p role="status">Comprobando el enlace…</p>;

  return (
    <form method="post" className="form" onSubmit={onSubmit} noValidate>
      <p>
        Elige una contraseña para entrar en tu cuenta de AMS con el correo <strong>{email}</strong>.
        Tus tutores podrán seguir gestionándola.
      </p>
      {banner && <Alert kind="error">{banner}</Alert>}
      <Field
        id="own-password"
        label="Contraseña"
        type="password"
        autoComplete="new-password"
        hint="Entre 12 y 128 caracteres."
        registration={register('password')}
        error={errors.password?.message}
      />
      <Field
        id="own-confirm"
        label="Repite la contraseña"
        type="password"
        autoComplete="new-password"
        registration={register('confirm')}
        error={errors.confirm?.message}
      />
      <SubmitButton busy={isSubmitting} busyLabel="Guardando…">
        Crear mi contraseña
      </SubmitButton>
    </form>
  );
}
