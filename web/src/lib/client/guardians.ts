// Guardianships (phase 1b) on the web: types of `/api/me/wards`, error texts and switching between the own account and
// a child's account. Pure helpers are unit tested; `switchAccount` is the only one with side effects.
import { clearCachedState } from './header-state';
import { http } from './http';

export interface WardItem {
  accountId: string;
  firstName: string;
  lastName: string;
  username: string;
  age: number | null;
  hasOwnAccess: boolean;
}

export interface PersonName {
  accountId: string;
  firstName: string;
  lastName: string;
}

export interface WardsResponse {
  wards: WardItem[];
  /** Who tutors the signed-in person's own account. */
  guardians: PersonName[];
  /** 18 or older with guardians: "Terminar las tutelas" is offered. */
  canEndGuardianships?: boolean;
}

export interface InvitationItem {
  id: string;
  email: string;
  expiresAt: string;
}

export interface GuardiansResponse {
  guardians: PersonName[];
  invitations: InvitationItem[];
  hasOwnAccess: boolean;
  /** Login e-mail of the child, or the e-mail of a pending own-access invitation. */
  ownAccessEmail: string | null;
}

/** Spanish text of the guardianship error codes (`code` of the API problem answers). */
export const GUARDIAN_MESSAGES: Record<string, string> = {
  not_guardian: 'No eres tutor de esta cuenta.',
  ward_adult: 'Solo puedes añadir cuentas de menores de 18 años.',
  guardian_minor: 'Un menor de edad no puede ser tutor.',
  too_many_wards: 'Has llegado al máximo de cuentas tuteladas. Escríbenos si necesitas más.',
  invitation_open: 'Ya hay una invitación pendiente para ese correo.',
  invalid_token: 'El enlace no es válido o ha caducado. Pide una invitación nueva.',
  guardianship_cycle: 'Esa cuenta no puede ser tutora de esta.',
  already_guardian: 'Ya eres tutor de esta cuenta.',
  last_guardian:
    'Es el único tutor de una cuenta sin acceso propio. Invita antes a otro tutor o dale acceso propio.',
  not_adult: 'Solo puedes terminar las tutelas cuando cumplas 18 años.',
  has_wards: 'Tienes hijos a tu cargo en la web: no puedes desmarcarlo.',
  has_own_access: 'Esta cuenta ya tiene acceso propio.',
  email_taken: 'Ese correo ya se usa para entrar en otra cuenta.',
  acting_as_ward: 'Vuelve a tu cuenta para hacer esto.',
};

export function guardianError(code: string | undefined, fallback: string): string {
  return (code && GUARDIAN_MESSAGES[code]) || fallback;
}

/** "Lucía García" */
export function fullName(person: { firstName: string; lastName: string }): string {
  return `${person.firstName} ${person.lastName}`.trim();
}

/** "10 años", or null when the birth date is unknown. */
export function ageLabel(age: number | null): string | null {
  if (age === null) return null;
  return age === 1 ? '1 año' : `${age} años`;
}

/** The `/tutela?token=` and `/acceso-propio?token=` pages read the token from the query string. */
export function tokenFrom(search: string): string | null {
  const token = new URLSearchParams(search).get('token');
  return token && token.length <= 200 ? token : null;
}

/**
 * Moves the session to a child's account (`accountId`) or back to the own one (`null`), forgets the cached header state
 * and opens Mi cuenta. Throws the API error if the switch is refused.
 */
export async function switchAccount(accountId: string | null, target = '/cuenta'): Promise<void> {
  await http.post('/api/me/acting-as', { accountId });
  clearCachedState();
  window.location.assign(target);
}
