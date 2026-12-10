import { zodResolver } from '@hookform/resolvers/zod';
import { useState } from 'react';
import { useForm } from 'react-hook-form';
import type { z } from 'zod';
import { AltchaField } from './AltchaField';
import { applyApiError } from './form-utils';
import { Alert, Field, SubmitButton } from './ui';
import { ERROR_MESSAGES } from '../lib/client/errors';
import { http } from '../lib/client/http';
import { CONTACT_SUBJECTS, MESSAGE_MAX, MESSAGE_MIN, contactSchema } from '../lib/client/schemas';

type Values = z.infer<typeof contactSchema>;
const FIELDS = ['name', 'email', 'subject', 'message', 'acceptPolicy'] as const;

export default function ContactForm() {
  const {
    register,
    handleSubmit,
    setError,
    watch,
    formState: { errors, isSubmitting },
  } = useForm<Values>({
    resolver: zodResolver(contactSchema),
    defaultValues: {
      name: '',
      email: '',
      subject: '' as unknown as Values['subject'],
      message: '',
      acceptPolicy: false,
    },
  });
  const [banner, setBanner] = useState<string | null>(null);
  const [done, setDone] = useState(false);
  const [altcha, setAltcha] = useState<string | null>(null);
  const [altchaKey, setAltchaKey] = useState(0);
  const length = (watch('message') ?? '').length;

  const onSubmit = handleSubmit(async (values) => {
    setBanner(null);
    if (!altcha) {
      setBanner(ERROR_MESSAGES.altcha_pending!);
      return;
    }
    try {
      await http.post('/api/contact', { ...values, altcha });
      setDone(true);
    } catch (error) {
      setBanner(applyApiError(error, setError, FIELDS));
    } finally {
      setAltchaKey((n) => n + 1); // a solution is single use
    }
  });

  if (done) {
    return (
      <Alert kind="success">
        <p>
          <strong>Mensaje enviado.</strong> Te responderemos lo antes posible. También te hemos
          enviado una copia a tu correo.
        </p>
      </Alert>
    );
  }

  return (
    <form method="post" className="form" onSubmit={onSubmit} noValidate>
      {banner && <Alert kind="error">{banner}</Alert>}
      <Field
        id="contact-name"
        label="Nombre"
        autoComplete="name"
        registration={register('name')}
        error={errors.name?.message}
      />
      <Field
        id="contact-email"
        label="Correo electrónico"
        type="email"
        autoComplete="email"
        registration={register('email')}
        error={errors.email?.message}
      />
      <Field
        id="contact-subject"
        label="Asunto"
        registration={register('subject')}
        error={errors.subject?.message}
      >
        <option value="">Elige un asunto…</option>
        {CONTACT_SUBJECTS.map((s) => (
          <option key={s} value={s}>
            {s}
          </option>
        ))}
      </Field>
      <Field
        id="contact-message"
        label="Mensaje"
        type="textarea"
        registration={register('message')}
        error={errors.message?.message}
        maxLength={MESSAGE_MAX}
        footer={`${length} / ${MESSAGE_MAX} caracteres (mínimo ${MESSAGE_MIN})`}
      />
      <Field
        id="contact-policy"
        label={
          <>
            He leído y acepto la <a href="/legal/privacidad">política de privacidad</a>
          </>
        }
        type="checkbox"
        hint="Solo usamos tus datos para responderte; no guardamos el mensaje."
        registration={register('acceptPolicy')}
        error={errors.acceptPolicy?.message}
      />
      <AltchaField onChange={setAltcha} resetKey={altchaKey} />
      <SubmitButton busy={isSubmitting}>Enviar mensaje</SubmitButton>
    </form>
  );
}
