import { useCallback, useEffect, useRef, useState } from 'react';
import { useForm } from 'react-hook-form';
import { AltchaField } from '../AltchaField';
import {
  AccountFields,
  ConsentFields,
  DataFields,
  DEFAULT_VALUES,
  FIELDS,
} from '../auth/register-steps';
import { applyApiError } from '../form-utils';
import { Alert, SubmitButton } from '../ui';
import { ERROR_MESSAGES } from '../../lib/client/errors';
import { ApiRequestError, http } from '../../lib/client/http';
import {
  buildJoinBody,
  initialJoinStep,
  JOIN_STEP_LABELS,
  joinNotice,
  resolveJoinSteps,
  type JoinNotice,
  type JoinPlan,
  type JoinSession,
  type JoinStep,
} from '../../lib/client/join';
import type { MembershipInfo } from '../../lib/client/membership';
import {
  ageBand,
  firstStepWithErrors,
  madridToday,
  SERVER_FIELD_ALIASES,
  validateStep,
  type ConsentTextInfo,
  type RegisterValues,
} from '../../lib/client/registration';
import type { Consent, ConsentType, Me, Profile } from '../../lib/client/types';
import WcaButton, { useWcaEnabled } from '../auth/WcaButton';
import { WcaJoinHint } from '../account/WcaPanel';
import { ChildPicker, JoinActingNotice, JoinForChooser, type JoinTarget } from './JoinFor';

interface CheckoutResponse {
  checkoutUrl: string;
  sessionId: string;
}

interface Loaded {
  session: JoinSession | null;
  plan: JoinPlan;
  alreadyMember: boolean;
}

async function loadSession(): Promise<Loaded> {
  let me: Me;
  try {
    me = await http.get<Me>('/api/me');
  } catch (error) {
    if (error instanceof ApiRequestError && error.isUnauthorized) {
      return { session: null, plan: resolveJoinSteps(null), alreadyMember: false };
    }
    throw error;
  }
  const [profile, consents, membership] = await Promise.all([
    http.get<Profile>('/api/me/profile'),
    http.get<Consent[]>('/api/me/consents'),
    // Best effort: the API answers 409 `already_member` anyway when the person submits.
    http.get<MembershipInfo>('/api/me/membership').catch(() => null),
  ]);
  const session = { me, profile, consents };
  return {
    session,
    plan: resolveJoinSteps(session),
    alreadyMember: membership?.isMember === true || membership?.state === 'payment_pending',
  };
}

export default function JoinWizard() {
  const {
    register,
    watch,
    getValues,
    reset,
    setError,
    clearErrors,
    setFocus,
    formState: { errors },
  } = useForm<RegisterValues>({ defaultValues: DEFAULT_VALUES });
  const [loaded, setLoaded] = useState<Loaded | null>(null);
  const [loadError, setLoadError] = useState<string | null>(null);
  const [step, setStep] = useState<JoinStep>('cuenta');
  // `checkout` = everything is on file, pay through POST /api/membership/checkout; `join` = send the data with it.
  const [mode, setMode] = useState<'join' | 'checkout'>('join');
  const [banner, setBanner] = useState<string | null>(null);
  const [notice, setNotice] = useState<JoinNotice | null>(null);
  const [busy, setBusy] = useState(false);
  const [altcha, setAltcha] = useState<string | null>(null);
  const [altchaKey, setAltchaKey] = useState(0);
  const [texts, setTexts] = useState<ConsentTextInfo[] | null>(null);
  const [textsError, setTextsError] = useState<string | null>(null);
  const [granted, setGranted] = useState<Partial<Record<ConsentType, boolean>>>({});
  const [target, setTarget] = useState<JoinTarget>(() =>
    typeof window !== 'undefined' &&
    new URLSearchParams(window.location.search).get('para') === 'hijo'
      ? 'child'
      : 'me',
  );
  const heading = useRef<HTMLHeadingElement>(null);
  const first = useRef(true);

  const load = useCallback(
    async (stepParam: string | null) => {
      try {
        const result = await loadSession();
        const profile = result.session?.profile ?? null;
        // "Para un hijo": the guardian acting on the child is its guardian, so its name is the first guess.
        const actor = result.session?.me.actor;
        reset({
          ...DEFAULT_VALUES,
          birthDate: profile?.birthDate ?? '',
          guardianFullName: actor ? `${actor.firstName} ${actor.lastName}`.trim() : '',
        });
        const prefill: Partial<Record<ConsentType, boolean>> = {};
        for (const c of result.session?.consents ?? [])
          if (c.granted === true) prefill[c.type] = true;
        setGranted(prefill);
        setMode(result.plan.resume ? 'checkout' : 'join');
        setStep(initialJoinStep(result.plan, stepParam));
        setLoaded(result);
        setLoadError(null);
      } catch (error) {
        setLoadError(error instanceof ApiRequestError && error.isNetwork ? 'network' : 'error');
      }
    },
    [reset],
  );

  useEffect(() => {
    void load(new URLSearchParams(window.location.search).get('step'));
  }, [load]);

  const plan = loaded?.plan;
  const needsTexts = plan !== undefined && !plan.resume;
  useEffect(() => {
    if (!needsTexts) return;
    http
      .get<ConsentTextInfo[]>('/api/membership/consent-texts')
      .then(setTexts)
      .catch(() => setTextsError(ERROR_MESSAGES.invalid ?? ''));
  }, [needsTexts]);

  useEffect(() => {
    if (first.current) {
      first.current = false;
      return;
    }
    heading.current?.focus();
  }, [step]);

  const session = loaded?.session ?? null;
  const wcaEnabled = useWcaEnabled();
  const profile = session?.profile ?? null;
  const birthDate = watch('birthDate');
  const band = ageBand(birthDate, madridToday());
  const birthLocked = profile?.birthDate != null;
  const guardianOnFile = profile?.guardian != null;
  const nifOnFile = profile?.nif != null;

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

  /** Client-side validation of one step: field codes, or a banner for the consents step. */
  const validate = (s: JoinStep): { fields?: Record<string, string>; banner?: string } => {
    if (s === 'cuenta') return { fields: validateStep('cuenta', getValues()) };
    if (s === 'datos') {
      return {
        fields: validateStep('datos', getValues(), madridToday(), {
          nif: nifOnFile,
          guardian: guardianOnFile,
        }),
      };
    }
    if (s === 'consentimientos') {
      if (!texts) return { banner: textsError ?? 'Cargando los textos legales…' };
      if (granted.data_processing !== true)
        return { banner: ERROR_MESSAGES.data_processing_required! };
    }
    return {};
  };

  const goTo = (s: JoinStep) => {
    setBanner(null);
    setNotice(null);
    setStep(s);
  };

  const next = () => {
    if (!plan) return;
    setBanner(null);
    const result = validate(step);
    if (result.banner) {
      setBanner(result.banner);
      return;
    }
    if (result.fields && place(result.fields)) return;
    clearErrors();
    goTo(plan.steps[plan.steps.indexOf(step) + 1] ?? step);
  };

  const submit = async () => {
    if (!plan) return;
    setBanner(null);
    setNotice(null);
    if (mode === 'join') {
      for (const s of plan.steps.filter((x) => x !== 'pago')) {
        const result = validate(s);
        if (result.banner || (result.fields && Object.keys(result.fields).length > 0)) {
          setStep(s);
          if (result.banner) setBanner(result.banner);
          else place(result.fields!);
          return;
        }
      }
      if (session === null && !altcha) {
        setBanner(ERROR_MESSAGES.altcha_pending!);
        return;
      }
    }
    setBusy(true);
    try {
      const response =
        mode === 'checkout'
          ? await http.post<CheckoutResponse>('/api/membership/checkout')
          : await http.post<CheckoutResponse>(
              '/api/membership/join',
              buildJoinBody(getValues(), texts ?? [], granted, { altcha, profile }),
            );
      // An anonymous join created the account and its session: the old CSRF token no longer matches.
      http.resetCsrf();
      window.location.assign(response.checkoutUrl);
      return; // stay "busy" while the browser leaves for the payment page
    } catch (error) {
      http.resetCsrf();
      handleError(error);
    }
    setBusy(false);
    setAltchaKey((n) => n + 1);
  };

  const handleError = (error: unknown) => {
    if (!(error instanceof ApiRequestError)) {
      setBanner(applyApiError(error, setError, FIELDS, SERVER_FIELD_ALIASES));
      return;
    }
    const special = joinNotice(error.code);
    if (special) {
      setNotice(special);
      return;
    }
    if (error.code === 'payment_provider_unavailable') {
      // The account / profile data were saved: retrying only needs the payment page.
      setMode('checkout');
      setBanner(
        `${ERROR_MESSAGES.payment_provider_unavailable!} Tus datos ya están guardados: no tendrás que volver a rellenarlos.`,
      );
      return;
    }
    if (error.code === 'profile_incomplete') {
      setBanner(ERROR_MESSAGES.profile_incomplete!);
      void load(null);
      return;
    }
    if (error.code === 'text_version_stale') {
      setTexts(null);
      http.get<ConsentTextInfo[]>('/api/membership/consent-texts').then(setTexts, () => undefined);
      setStep('consentimientos');
    }
    const target = firstStepWithErrors(Object.keys(error.errors));
    if (target && plan?.steps.includes(target)) setStep(target);
    setBanner(applyApiError(error, setError, FIELDS, SERVER_FIELD_ALIASES));
  };

  if (loadError) {
    return (
      <Alert kind="error">
        {loadError === 'network'
          ? 'No hemos podido conectar con el servidor. Comprueba tu conexión e inténtalo de nuevo.'
          : 'No hemos podido cargar tus datos. Recarga la página e inténtalo de nuevo.'}
      </Alert>
    );
  }
  if (!loaded || !plan) return <p role="status">Cargando…</p>;

  // Guardianships: a signed-in adult on its own account may join for a child; while acting, the wizard is the child's.
  const acting = session?.me.actor != null;
  const canChoose =
    session !== null && !acting && ageBand(profile?.birthDate ?? '')?.isMinor !== true;
  const top = (
    <>
      {acting && session && <JoinActingNotice me={session.me} />}
      {canChoose && <JoinForChooser value={target} onChange={setTarget} />}
    </>
  );
  if (canChoose && target === 'child') {
    return (
      <>
        {top}
        <ChildPicker />
      </>
    );
  }
  if (loaded.alreadyMember) {
    return (
      <>
        {top}
        <Alert kind="success">
          <p>
            {acting && session ? (
              <>
                <strong>{session.me.firstName} ya es socio o socia.</strong> Puedes ver su cuota y
                sus recibos en su cuenta.
              </>
            ) : (
              <>
                <strong>Ya eres socio o socia.</strong> Puedes ver tu cuota y tus recibos en tu
                cuenta.
              </>
            )}
          </p>
          <p>
            <a href="/cuenta?tab=socio">Ir a Mi cuenta</a>
          </p>
        </Alert>
      </>
    );
  }

  const index = plan.steps.indexOf(step);
  const today = madridToday();
  const last = step === 'pago';

  return (
    <>
      {top}
      <form
        method="post"
        className="form"
        noValidate
        onSubmit={(e) => {
          e.preventDefault();
          if (last) void submit();
          else next();
        }}
      >
        <ol className="steps" aria-label="Pasos para hacerte socio">
          {plan.steps.map((s, i) => (
            <li key={s} aria-current={s === step ? 'step' : undefined}>
              {i + 1}. {JOIN_STEP_LABELS[s]}
            </li>
          ))}
        </ol>
        <h2 ref={heading} tabIndex={-1}>
          Paso {index + 1} de {plan.steps.length}: {JOIN_STEP_LABELS[step]}
        </h2>
        {banner && <Alert kind="error">{banner}</Alert>}
        {notice && (
          <Alert kind="error">
            <p>{notice.message}</p>
            {notice.link && (
              <p>
                <a href={notice.link.href}>{notice.link.label}</a>
              </p>
            )}
          </Alert>
        )}

        {plan.steps.includes('cuenta') && (
          <div hidden={step !== 'cuenta'}>
            <WcaButton enabled={wcaEnabled} returnUrl="/hazte-socio" label="Continuar con la WCA" />
            <AccountFields register={register} errors={errors} />
            <p>
              ¿Ya tienes cuenta? <a href="/acceder?returnUrl=%2Fhazte-socio">Inicia sesión</a>
            </p>
          </div>
        )}

        {session !== null && !acting && step === plan.steps[0] && <WcaJoinHint />}

        {plan.steps.includes('datos') && (
          <div hidden={step !== 'datos'}>
            <DataFields
              register={register}
              errors={errors}
              band={band}
              today={today}
              birthDateLocked={birthLocked}
              hideGuardian={guardianOnFile}
              hideNif={nifOnFile}
              intro={
                acting
                  ? 'Revisa la fecha de nacimiento de tu hijo o hija y completa tus datos como su tutor o tutora (nombre, NIF y correo).'
                  : 'Necesitamos tu fecha de nacimiento para saber si hace falta la autorización de un tutor o tutora y, si eres mayor de edad, tu NIF o NIE.'
              }
            />
          </div>
        )}

        {plan.steps.includes('consentimientos') && (
          <div hidden={step !== 'consentimientos'}>
            <ConsentFields
              band={band}
              texts={texts}
              textsError={textsError}
              granted={granted}
              onChange={(type, value) => setGranted((g) => ({ ...g, [type]: value }))}
            />
          </div>
        )}

        {step === 'pago' && <FeeSummary />}
        {step === 'pago' && mode === 'join' && session === null && (
          <AltchaField onChange={setAltcha} resetKey={altchaKey} />
        )}

        <div className="form-actions">
          {index > 0 && (
            <button
              type="button"
              className="btn-button btn-button--secondary"
              onClick={() => goTo(plan.steps[index - 1]!)}
            >
              Atrás
            </button>
          )}
          {last ? (
            <SubmitButton busy={busy} busyLabel="Abriendo el pago…">
              Pagar con tarjeta
            </SubmitButton>
          ) : (
            <button type="submit">Siguiente</button>
          )}
        </div>
      </form>
    </>
  );
}

/**
 * Fee summary shown before paying.
 * BORRADOR — pendiente de texto legal (U-11): wording to be replaced by the approved legal text.
 */
function FeeSummary() {
  return (
    <section aria-labelledby="fee-title" className="consent">
      <h3 id="fee-title">Cuota de socio</h3>
      <p>
        <strong>10 € al año</strong>, pagados con tarjeta en la página segura de nuestro proveedor
        de pagos (Stripe). No guardamos los datos de tu tarjeta.
      </p>
      <ul>
        <li>La cuota se renueva automáticamente cada año con la misma tarjeta.</li>
        <li>
          Puedes darte de baja cuando quieras desde Mi cuenta: la baja se aplica al final del
          periodo ya pagado.
        </li>
        <li>
          Tienes 14 días naturales desde cada pago para desistir y te devolvemos la cuota entera.
          Pasado ese plazo, la cuota no se devuelve.
        </li>
      </ul>
      <p>
        Lee las <a href="/legal/condiciones-cuota">condiciones de la cuota de socio</a> y cómo
        tratamos tus datos en la <a href="/legal/privacidad">política de privacidad</a>.
      </p>
      <p>
        <small>
          <strong>BORRADOR — pendiente de texto legal (U-11).</strong> Este resumen es provisional.
        </small>
      </p>
    </section>
  );
}
