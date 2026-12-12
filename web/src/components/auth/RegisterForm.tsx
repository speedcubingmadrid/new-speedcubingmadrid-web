import { useEffect, useRef, useState } from 'react';
import { useForm } from 'react-hook-form';
import { AltchaField } from '../AltchaField';
import { AccountFields, ConsentFields, DataFields, DEFAULT_VALUES, FIELDS } from './register-steps';
import { applyApiError } from '../form-utils';
import { Alert, SubmitButton } from '../ui';
import { ERROR_MESSAGES } from '../../lib/client/errors';
import { ApiRequestError, http } from '../../lib/client/http';
import {
  ageBand,
  buildRegisterBody,
  firstStepWithErrors,
  isRegisterStep,
  madridToday,
  REGISTER_STEP_LABELS,
  REGISTER_STEPS,
  SERVER_FIELD_ALIASES,
  validateStep,
  type ConsentTextInfo,
  type RegisterStep,
  type RegisterValues,
} from '../../lib/client/registration';
import { clearStep, saveStep, takeStep } from '../../lib/client/step-restore';
import type { ConsentType } from '../../lib/client/types';

const PATH = '/registro';

export default function RegisterForm() {
  const {
    register,
    watch,
    getValues,
    setError,
    clearErrors,
    setFocus,
    formState: { errors },
  } = useForm<RegisterValues>({ defaultValues: DEFAULT_VALUES });
  const [step, setStep] = useState<RegisterStep>('cuenta');
  const [banner, setBanner] = useState<string | null>(null);
  const [done, setDone] = useState(false);
  const [busy, setBusy] = useState(false);
  const [altcha, setAltcha] = useState<string | null>(null);
  const [altchaKey, setAltchaKey] = useState(0);
  const [texts, setTexts] = useState<ConsentTextInfo[] | null>(null);
  const [textsError, setTextsError] = useState<string | null>(null);
  const [granted, setGranted] = useState<Partial<Record<ConsentType, boolean>>>({});
  const heading = useRef<HTMLHeadingElement>(null);
  const first = useRef(true);

  // Only the step name is remembered (never the password nor any personal data).
  useEffect(() => {
    const saved = takeStep(PATH);
    if (isRegisterStep(saved)) setStep(saved);
  }, []);
  useEffect(() => {
    if (!done) saveStep(PATH, step);
    if (first.current) {
      first.current = false;
      return;
    }
    heading.current?.focus();
  }, [step, done]);

  useEffect(() => {
    http
      .get<ConsentTextInfo[]>('/api/membership/consent-texts')
      .then(setTexts)
      .catch(() => setTextsError(ERROR_MESSAGES.invalid ?? ''));
  }, []);

  const birthDate = watch('birthDate');
  const band = ageBand(birthDate, madridToday());

  const place = (codes: Record<string, string>): boolean => {
    clearErrors();
    const fields = Object.keys(codes);
    for (const field of fields) {
      setError(field as (typeof FIELDS)[number], {
        type: 'validate',
        message: codes[field] ?? 'invalid',
      });
    }
    if (fields[0]) setFocus(fields[0] as (typeof FIELDS)[number]);
    return fields.length > 0;
  };

  const next = () => {
    setBanner(null);
    if (place(validateStep(step, getValues()))) return;
    setStep(REGISTER_STEPS[REGISTER_STEPS.indexOf(step) + 1] ?? step);
  };

  const submit = async () => {
    setBanner(null);
    const values = getValues();
    for (const s of ['cuenta', 'datos'] as const) {
      const codes = validateStep(s, values);
      if (Object.keys(codes).length > 0) {
        setStep(s);
        place(codes);
        return;
      }
    }
    if (!texts) {
      setBanner(textsError ?? 'Cargando los textos legales…');
      return;
    }
    if (granted.data_processing !== true) {
      setBanner(ERROR_MESSAGES.data_processing_required!);
      return;
    }
    if (!altcha) {
      setBanner(ERROR_MESSAGES.altcha_pending!);
      return;
    }
    setBusy(true);
    try {
      await http.post(
        '/api/membership/register',
        buildRegisterBody(values, texts, granted, altcha),
      );
      clearStep(PATH);
      setDone(true);
    } catch (error) {
      if (error instanceof ApiRequestError && error.code === 'text_version_stale') {
        setTexts(null);
        http
          .get<ConsentTextInfo[]>('/api/membership/consent-texts')
          .then(setTexts, () => undefined);
      }
      const target =
        error instanceof ApiRequestError ? firstStepWithErrors(Object.keys(error.errors)) : null;
      if (target) setStep(target);
      // Field errors land on their inputs (aliases map `guardian.*`); the rest goes to the banner.
      setBanner(applyApiError(error, setError, FIELDS, SERVER_FIELD_ALIASES));
    } finally {
      setBusy(false);
      setAltchaKey((n) => n + 1);
    }
  };

  if (done) {
    return (
      <div>
        <Alert kind="success">
          <p>
            <strong>Revisa tu correo.</strong> Te hemos enviado un correo para confirmar tu
            dirección.
          </p>
          <p>
            Si ya tenías una cuenta con ese correo, también te hemos escrito con instrucciones. El
            enlace caduca en 1 hora.
          </p>
        </Alert>
        <p>
          <a href="/acceder">Ir a iniciar sesión</a>
        </p>
      </div>
    );
  }

  const index = REGISTER_STEPS.indexOf(step);
  const today = madridToday();

  return (
    <form
      method="post"
      className="form"
      noValidate
      onSubmit={(e) => {
        e.preventDefault();
        if (step === 'consentimientos') void submit();
        else next();
      }}
    >
      <ol className="steps" aria-label="Pasos del registro">
        {REGISTER_STEPS.map((s, i) => (
          <li key={s} aria-current={s === step ? 'step' : undefined}>
            {i + 1}. {REGISTER_STEP_LABELS[s]}
          </li>
        ))}
      </ol>
      <h2 ref={heading} tabIndex={-1}>
        Paso {index + 1} de {REGISTER_STEPS.length}: {REGISTER_STEP_LABELS[step]}
      </h2>
      {banner && <Alert kind="error">{banner}</Alert>}

      <div hidden={step !== 'cuenta'}>
        <AccountFields register={register} errors={errors} />
      </div>

      <div hidden={step !== 'datos'}>
        <DataFields
          register={register}
          errors={errors}
          band={band}
          today={today}
          intro="Necesitamos tu fecha de nacimiento para saber si hace falta la autorización de un tutor o tutora y, si eres mayor de edad, tu NIF o NIE. Así, cuando quieras hacerte socio, ya tendrás el perfil listo."
        />
      </div>

      <div hidden={step !== 'consentimientos'}>
        <ConsentFields
          band={band}
          texts={texts}
          textsError={textsError}
          granted={granted}
          onChange={(type, value) => setGranted((g) => ({ ...g, [type]: value }))}
        />
        {step === 'consentimientos' && <AltchaField onChange={setAltcha} resetKey={altchaKey} />}
      </div>

      <div className="form-actions">
        {index > 0 && (
          <button
            type="button"
            className="btn-button btn-button--secondary"
            onClick={() => setStep(REGISTER_STEPS[index - 1]!)}
          >
            Atrás
          </button>
        )}
        {step === 'consentimientos' ? (
          <SubmitButton busy={busy} busyLabel="Creando cuenta…">
            Crear cuenta
          </SubmitButton>
        ) : (
          <button type="submit">Siguiente</button>
        )}
      </div>
      <p>
        ¿Ya tienes cuenta? <a href="/acceder">Inicia sesión</a>
      </p>
    </form>
  );
}
