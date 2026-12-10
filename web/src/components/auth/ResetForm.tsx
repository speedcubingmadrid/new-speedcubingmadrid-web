import { zodResolver } from '@hookform/resolvers/zod';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import type { z } from 'zod';
import { applyApiError } from '../form-utils';
import { Alert, Field, SubmitButton } from '../ui';
import { ApiRequestError, http } from '../../lib/client/http';
import { resetSchema } from '../../lib/client/schemas';

type Values = z.infer<typeof resetSchema>;

export default function ResetForm({ token }: { token: string }) {
  const {
    register,
    handleSubmit,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<Values>({
    resolver: zodResolver(resetSchema),
    defaultValues: { newPassword: '', confirm: '' },
  });
  const [banner, setBanner] = useState<string | null>(null);
  const [invalidToken, setInvalidToken] = useState(false);
  const [done, setDone] = useState(false);

  const onSubmit = handleSubmit(async (values) => {
    setBanner(null);
    try {
      await http.post('/api/auth/reset-password', { token, newPassword: values.newPassword });
      setDone(true);
    } catch (error) {
      if (
        error instanceof ApiRequestError &&
        (error.code === 'invalid_token' || error.errors.token)
      ) {
        setInvalidToken(true);
      }
      setBanner(applyApiError(error, setError, ['newPassword']));
    }
  });

  if (done) {
    return (
      <div>
        <Alert kind="success">
          Contraseña cambiada. Hemos cerrado tus sesiones en todos los dispositivos.
        </Alert>
        <p>
          <a className="btn" href="/acceder">
            Iniciar sesión
          </a>
        </p>
      </div>
    );
  }

  return (
    <form method="post" className="form" onSubmit={onSubmit} noValidate>
      {banner && <Alert kind="error">{banner}</Alert>}
      {invalidToken && (
        <p>
          <a href="/recuperar">Pedir un enlace nuevo</a>
        </p>
      )}
      <Field
        id="reset-password"
        label="Nueva contraseña"
        type="password"
        autoComplete="new-password"
        hint="Entre 12 y 128 caracteres."
        registration={register('newPassword')}
        error={errors.newPassword?.message}
      />
      <Field
        id="reset-confirm"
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
