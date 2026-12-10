import { zodResolver } from '@hookform/resolvers/zod';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import type { z } from 'zod';
import { applyApiError } from '../form-utils';
import { Alert, Field, SubmitButton } from '../ui';
import { http } from '../../lib/client/http';
import { forgotSchema } from '../../lib/client/schemas';

type Values = z.infer<typeof forgotSchema>;

export default function ForgotForm() {
  const {
    register,
    handleSubmit,
    setError,
    formState: { errors, isSubmitting },
  } = useForm<Values>({ resolver: zodResolver(forgotSchema), defaultValues: { email: '' } });
  const [banner, setBanner] = useState<string | null>(null);
  const [done, setDone] = useState(false);

  const onSubmit = handleSubmit(async (values) => {
    setBanner(null);
    try {
      await http.post('/api/auth/forgot-password', values);
      setDone(true); // always the same answer: the API does not reveal whether the account exists
    } catch (error) {
      setBanner(applyApiError(error, setError, ['email']));
    }
  });

  if (done) {
    return (
      <Alert kind="success">Si existe una cuenta con ese correo, te hemos enviado un enlace.</Alert>
    );
  }

  return (
    <form method="post" className="form" onSubmit={onSubmit} noValidate>
      {banner && <Alert kind="error">{banner}</Alert>}
      <Field
        id="forgot-email"
        label="Correo electrónico"
        type="email"
        autoComplete="email"
        registration={register('email')}
        error={errors.email?.message}
      />
      <SubmitButton busy={isSubmitting}>Enviar enlace</SubmitButton>
      <p>
        <a href="/acceder">Volver a iniciar sesión</a>
      </p>
    </form>
  );
}
