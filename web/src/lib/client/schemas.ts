// zod schemas for the forms. Messages are error codes (see errors.ts), mirroring the server rules.
import { z } from 'zod';

// No code generation: zod's JIT probes `new Function`, which the CSP (no 'unsafe-eval') blocks and the browser logs
// as a CSP violation on every page with a form (Lighthouse, 2026-12-10). Must run before the first object schema.
z.config({ jitless: true });

const name = z.string().trim().min(1, 'name_required').max(60, 'name_too_long');
const email = z
  .string()
  .trim()
  .min(1, 'email_required')
  .max(254, 'email_too_long')
  .pipe(z.email('email_invalid'));
const newPassword = z.string().min(12, 'password_too_short').max(128, 'password_too_long');

export const loginSchema = z.object({
  email: z.string().trim().min(1, 'email_required'),
  password: z.string().min(1, 'password_required'),
  rememberMe: z.boolean(),
});

export const registerSchema = z.object({
  firstName: name,
  lastName: name,
  email,
  password: newPassword,
});

// Registration wizard (Cuenta -> Datos -> Consentimientos). The account step is `registerSchema`; the data step
// checks the birth date here and the guardian block (only when under 18) with `guardianSchema`.
export const registerAccountSchema = registerSchema;

export const registerDataSchema = z.object({
  birthDate: z
    .string()
    .trim()
    .min(1, 'birth_date_required')
    .regex(/^\d{4}-\d{2}-\d{2}$/, 'birth_date_invalid'),
});

export const forgotSchema = z.object({ email });

export const resetSchema = z
  .object({ newPassword, confirm: z.string() })
  .refine((v) => v.newPassword === v.confirm, { path: ['confirm'], message: 'password_mismatch' });

export const accountSchema = z.object({
  firstName: name,
  lastName: name,
  contactEmail: z.union([z.literal(''), email]),
});

export const changeEmailSchema = z.object({
  newEmail: email,
  password: z.string().min(1, 'password_required'),
});

export const changePasswordSchema = z
  .object({
    currentPassword: z.string().min(1, 'password_required'),
    newPassword,
    confirm: z.string(),
  })
  .refine((v) => v.newPassword === v.confirm, { path: ['confirm'], message: 'password_mismatch' });

/** Unlinking the WCA: the account gets back an e-mail + password sign-in with this new password. */
export const unlinkWcaSchema = z
  .object({
    newPassword,
    confirm: z.string(),
  })
  .refine((v) => v.newPassword === v.confirm, { path: ['confirm'], message: 'password_mismatch' });

/** Mi cuenta > Hijos y tutores > "Añadir hijo": the child's name and birth date (under 18, checked by the server). */
export const addChildSchema = z.object({
  firstName: name,
  lastName: name,
  birthDate: z
    .string()
    .trim()
    .min(1, 'birth_date_required')
    .regex(/^\d{4}-\d{2}-\d{2}$/, 'birth_date_invalid'),
});

/** Invite another guardian, or send a child the link to create its own password. */
export const emailOnlySchema = z.object({ email });

/** `/acceso-propio`: the child chooses its password. */
export const ownAccessSchema = z
  .object({ password: newPassword, confirm: z.string() })
  .refine((v) => v.password === v.confirm, { path: ['confirm'], message: 'password_mismatch' });

export const profileSchema = z.object({
  birthDate: z
    .string()
    .trim()
    .min(1, 'birth_date_required')
    .regex(/^\d{4}-\d{2}-\d{2}$/, 'birth_date_invalid'),
  nif: z.string().trim().max(20, 'nif_invalid'),
  phone: z.string().trim().max(30, 'phone_invalid'),
});

export const guardianSchema = z.object({
  fullName: z.string().trim().min(1, 'guardian_name_required').max(120, 'name_too_long'),
  nif: z.string().trim().min(1, 'guardian_nif_required').max(20, 'guardian_nif_invalid'),
  email,
  phone: z.string().trim().max(30, 'guardian_phone_invalid'),
});

export const CONTACT_SUBJECTS = ['General', 'Socios', 'Liga', 'Competiciones', 'Otro'] as const;
export const MESSAGE_MIN = 10;
export const MESSAGE_MAX = 5000;

export const contactSchema = z.object({
  name: z.string().trim().min(1, 'name_required').max(100, 'name_too_long'),
  email,
  subject: z.enum(CONTACT_SUBJECTS, { error: 'subject_invalid' }),
  message: z
    .string()
    .trim()
    .min(MESSAGE_MIN, 'message_too_short')
    .max(MESSAGE_MAX, 'message_too_long'),
  acceptPolicy: z.boolean().refine((v) => v, { message: 'accept_policy_required' }),
});
