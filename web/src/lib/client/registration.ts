// Pure helpers of the registration wizard (docs/technical/web-frontend.md): age from the Madrid calendar date,
// per-step validation, the request body and the mapping of server error fields to wizard steps.
import type { ZodType } from 'zod';
import { guardianSchema, registerAccountSchema, registerDataSchema } from './schemas';
import type { ConsentType } from './types';

export type RegisterStep = 'cuenta' | 'datos' | 'consentimientos';
export const REGISTER_STEPS: readonly RegisterStep[] = ['cuenta', 'datos', 'consentimientos'];
export const REGISTER_STEP_LABELS: Record<RegisterStep, string> = {
  cuenta: 'Cuenta',
  datos: 'Datos',
  consentimientos: 'Consentimientos',
};

export function isRegisterStep(value: string | null): value is RegisterStep {
  return value !== null && (REGISTER_STEPS as readonly string[]).includes(value);
}

/** Today as `yyyy-MM-dd` in Europe/Madrid (the server computes ages with that calendar). */
export function madridToday(now: Date = new Date()): string {
  return new Intl.DateTimeFormat('en-CA', {
    timeZone: 'Europe/Madrid',
    year: 'numeric',
    month: '2-digit',
    day: '2-digit',
  }).format(now);
}

/** Completed years on `today`, or `null` when `birthDate` is not a real date between 1900 and `today`. */
export function ageOn(birthDate: string, today: string): number | null {
  const b = /^(\d{4})-(\d{2})-(\d{2})$/.exec(birthDate);
  const t = /^(\d{4})-(\d{2})-(\d{2})$/.exec(today);
  if (!b || !t) return null;
  const [by, bm, bd] = [Number(b[1]), Number(b[2]), Number(b[3])];
  const [ty, tm, td] = [Number(t[1]), Number(t[2]), Number(t[3])];
  const probe = new Date(Date.UTC(by, bm - 1, bd));
  if (probe.getUTCFullYear() !== by || probe.getUTCMonth() !== bm - 1 || probe.getUTCDate() !== bd)
    return null;
  if (by < 1900 || birthDate > today) return null;
  // Lexicographic month/day comparison; 29 February birthdays age on 1 March in non-leap years.
  let age = ty - by;
  if (tm < bm || (tm === bm && td < bd)) age -= 1;
  return age;
}

export interface AgeBand {
  age: number;
  isMinor: boolean;
  isUnder14: boolean;
}

export function ageBand(birthDate: string, today: string = madridToday()): AgeBand | null {
  const age = ageOn(birthDate, today);
  return age === null ? null : { age, isMinor: age < 18, isUnder14: age < 14 };
}

export interface RegisterValues {
  firstName: string;
  lastName: string;
  email: string;
  password: string;
  birthDate: string;
  /** The person's own NIF/NIE: required from 18, optional below. */
  nif: string;
  guardianFullName: string;
  guardianNif: string;
  guardianEmail: string;
  guardianPhone: string;
}

export type FieldCodes = Record<string, string>;

function firstCodes(schema: ZodType, value: unknown, rename: (key: string) => string): FieldCodes {
  const result = schema.safeParse(value);
  const out: FieldCodes = {};
  if (!result.success) {
    for (const issue of result.error.issues) {
      const key = rename(String(issue.path[0] ?? ''));
      if (!(key in out)) out[key] = issue.message;
    }
  }
  return out;
}

const GUARDIAN_FIELDS: Record<string, string> = {
  fullName: 'guardianFullName',
  nif: 'guardianNif',
  email: 'guardianEmail',
  phone: 'guardianPhone',
};

/** What a signed-in person already has on file (the "Hazte socio" wizard skips those fields). */
export interface OnFile {
  nif?: boolean;
  guardian?: boolean;
}

/**
 * Client-side validation of one step: `{ field: code }`, empty when valid. The person's NIF is required from 18;
 * guardian fields only when under 18. Fields already on file are not checked.
 */
export function validateStep(
  step: RegisterStep,
  v: RegisterValues,
  today: string = madridToday(),
  onFile: OnFile = {},
): FieldCodes {
  if (step === 'cuenta') {
    return firstCodes(
      registerAccountSchema,
      { firstName: v.firstName, lastName: v.lastName, email: v.email, password: v.password },
      (k) => k,
    );
  }
  if (step !== 'datos') return {};

  const errors = firstCodes(registerDataSchema, { birthDate: v.birthDate }, (k) => k);
  if (Object.keys(errors).length > 0) return errors;
  const band = ageBand(v.birthDate, today);
  if (!band) {
    errors.birthDate = v.birthDate > today ? 'birth_date_future' : 'birth_date_too_old';
    return errors;
  }
  const nif = v.nif.trim();
  if (!onFile.nif) {
    if (!band.isMinor && nif === '') errors.nif = 'nif_required';
    else if (nif.length > 20) errors.nif = 'nif_invalid';
  }
  if (band.isMinor && !onFile.guardian) {
    const guardian = firstCodes(
      guardianSchema,
      {
        fullName: v.guardianFullName,
        nif: v.guardianNif,
        email: v.guardianEmail,
        phone: v.guardianPhone,
      },
      (k) => GUARDIAN_FIELDS[k] ?? k,
    );
    if (guardian.guardianEmail === 'email_required')
      guardian.guardianEmail = 'guardian_email_required';
    if (guardian.guardianEmail === 'email_invalid')
      guardian.guardianEmail = 'guardian_email_invalid';
    if (!guardian.guardianFullName && !v.guardianFullName.trim().includes(' '))
      guardian.guardianFullName = 'guardian_name_incomplete';
    Object.assign(errors, guardian);
  }
  return errors;
}

/** Server error field names (`guardian.fullName`, ...) to the wizard's form field names. */
export const SERVER_FIELD_ALIASES: Record<string, string> = {
  'guardian.fullName': 'guardianFullName',
  'guardian.nif': 'guardianNif',
  'guardian.email': 'guardianEmail',
  'guardian.phone': 'guardianPhone',
};

/** The step a (server or form) error field belongs to. */
export function stepOfField(field: string): RegisterStep {
  if (
    field === 'birthDate' ||
    field === 'nif' ||
    field === 'guardian' ||
    field.startsWith('guardian')
  )
    return 'datos';
  if (field === 'consents') return 'consentimientos';
  return 'cuenta';
}

/** First wizard step holding any of the given error fields, or `null`. */
export function firstStepWithErrors(fields: string[]): RegisterStep | null {
  for (const step of REGISTER_STEPS) {
    if (fields.some((f) => stepOfField(f) === step)) return step;
  }
  return null;
}

export interface ConsentTextInfo {
  type: ConsentType;
  textVersion: string;
  text: string;
  required: boolean;
}

export interface RegisterBody {
  firstName: string;
  lastName: string;
  email: string;
  password: string;
  birthDate: string;
  nif: string | null;
  guardian: { fullName: string; nif: string; email: string; phone: string | null } | null;
  consents: { type: ConsentType; granted: boolean; textVersion: string }[];
  altcha: string;
}

/** Request body of `POST /api/membership/register`. The guardian is sent only when the person is under 18. */
export function buildRegisterBody(
  v: RegisterValues,
  texts: ConsentTextInfo[],
  granted: Partial<Record<ConsentType, boolean>>,
  altcha: string,
  today: string = madridToday(),
): RegisterBody {
  const band = ageBand(v.birthDate, today);
  const phone = v.guardianPhone.trim();
  return {
    firstName: v.firstName.trim(),
    lastName: v.lastName.trim(),
    email: v.email.trim(),
    password: v.password,
    birthDate: v.birthDate,
    nif: v.nif.trim() === '' ? null : v.nif.trim(),
    guardian: band?.isMinor
      ? {
          fullName: v.guardianFullName.trim(),
          nif: v.guardianNif.trim(),
          email: v.guardianEmail.trim(),
          phone: phone === '' ? null : phone,
        }
      : null,
    consents: texts.map((t) => ({
      type: t.type,
      granted: granted[t.type] === true,
      textVersion: t.textVersion,
    })),
    altcha,
  };
}
