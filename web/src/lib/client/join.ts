// Pure helpers of the "Hazte socio" wizard (docs/functional/membership.md): which steps apply, where to start,
// the request body of `POST /api/membership/join` and the notices for the join-specific error codes.
import { pendingSteps } from './profile-steps';
import {
  ageBand,
  madridToday,
  type ConsentTextInfo,
  type RegisterBody,
  type RegisterValues,
} from './registration';
import type { Consent, ConsentType, Me, Profile } from './types';

export type JoinStep = 'cuenta' | 'datos' | 'consentimientos' | 'pago';
export const JOIN_STEP_LABELS: Record<JoinStep, string> = {
  cuenta: 'Cuenta',
  datos: 'Datos',
  consentimientos: 'Consentimientos',
  pago: 'Resumen y pago',
};

export function isJoinStep(value: string | null | undefined): value is JoinStep {
  return value === 'cuenta' || value === 'datos' || value === 'consentimientos' || value === 'pago';
}

/** What the wizard knows about a signed-in visitor (`null` = anonymous). */
export interface JoinSession {
  me: Me;
  profile: Profile;
  consents: Consent[];
}

export interface JoinPlan {
  /** Steps to show, in order; `pago` is always last. */
  steps: JoinStep[];
  /** Signed in with nothing left to fill: pay through `POST /api/membership/checkout`. */
  resume: boolean;
}

/**
 * Anonymous: all four steps. Signed in: the account step is skipped, and so is each of the data / consent steps
 * whose information is already complete (same rules as the "complete your profile" nudge).
 */
export function resolveJoinSteps(session: JoinSession | null): JoinPlan {
  if (!session) return { steps: ['cuenta', 'datos', 'consentimientos', 'pago'], resume: false };
  const pending = pendingSteps(session.me, session.profile, session.consents);
  const steps: JoinStep[] = [];
  if (pending.includes('profile') || pending.includes('guardian')) steps.push('datos');
  if (pending.includes('consents')) steps.push('consentimientos');
  steps.push('pago');
  return { steps, resume: steps.length === 1 };
}

/**
 * First step to show. `?step=pago` (the Stripe cancel URL) only jumps to the payment summary when nothing is missing;
 * otherwise the wizard starts at the first step that still needs input.
 */
export function initialJoinStep(plan: JoinPlan, stepParam: string | null): JoinStep {
  if (stepParam === 'pago' && plan.resume) return 'pago';
  return plan.steps[0]!;
}

export interface JoinSubmitBody {
  birthDate?: string;
  nif?: string | null;
  guardian?: RegisterBody['guardian'];
  consents: RegisterBody['consents'];
  firstName?: string;
  lastName?: string;
  email?: string;
  password?: string;
  altcha?: string;
}

/**
 * Body of `POST /api/membership/join`. Anonymous: the full registration body (+ ALTCHA). Signed in: only what is
 * missing (birth date when not stored yet, NIF when none is stored, guardian for a minor without guardian data) plus
 * the consents.
 */
export function buildJoinBody(
  values: RegisterValues,
  texts: ConsentTextInfo[],
  granted: Partial<Record<ConsentType, boolean>>,
  opts: { altcha: string | null; profile: Profile | null },
  today: string = madridToday(),
): JoinSubmitBody {
  const consents = texts.map((t) => ({
    type: t.type,
    granted: granted[t.type] === true,
    textVersion: t.textVersion,
  }));
  const phone = values.guardianPhone.trim();
  const guardian = {
    fullName: values.guardianFullName.trim(),
    nif: values.guardianNif.trim(),
    email: values.guardianEmail.trim(),
    phone: phone === '' ? null : phone,
  };

  if (opts.profile === null) {
    const band = ageBand(values.birthDate, today);
    return {
      firstName: values.firstName.trim(),
      lastName: values.lastName.trim(),
      email: values.email.trim(),
      password: values.password,
      birthDate: values.birthDate,
      nif: values.nif.trim() === '' ? null : values.nif.trim(),
      guardian: band?.isMinor ? guardian : null,
      consents,
      altcha: opts.altcha ?? '',
    };
  }

  const body: JoinSubmitBody = { consents };
  if (!opts.profile.birthDate) body.birthDate = values.birthDate;
  const birth = opts.profile.birthDate ?? values.birthDate;
  const band = ageBand(birth, today);
  if (band?.isMinor && !opts.profile.guardian) body.guardian = guardian;
  if (!opts.profile.nif && values.nif.trim() !== '') body.nif = values.nif.trim();
  return body;
}

export interface JoinNotice {
  message: string;
  link?: { href: string; label: string };
}

/** Notices for the codes that need a link, not just a message. `null` = use the generic banner. */
export function joinNotice(code: string | undefined): JoinNotice | null {
  if (code === 'account_exists') {
    return {
      message: 'Ya tienes cuenta con ese correo: inicia sesión para hacerte socio.',
      link: { href: '/acceder?returnUrl=%2Fhazte-socio', label: 'Iniciar sesión' },
    };
  }
  if (code === 'already_member') {
    return {
      message: 'Ya eres socio o socia.',
      link: { href: '/cuenta?tab=socio', label: 'Ver mi estado de socio' },
    };
  }
  return null;
}
