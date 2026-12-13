// Which steps of "complete your profile" are still pending. Pure so it can be unit tested.
import type { Consent, Me, Profile } from './types';

export type StepId = 'profile' | 'guardian' | 'decision' | 'consents';

export const STEP_LABELS: Record<StepId, string> = {
  profile: 'Datos personales',
  guardian: 'Datos del tutor o tutora',
  decision: 'Datos del tutor o tutora (conservar o borrar)',
  consents: 'Consentimientos',
};

/**
 * Mirrors the server's `profileComplete` rule (docs/technical/membership.md): birth date known, NIF from 18, guardian
 * data when under 18, required consents granted. The phone is optional. The keep/delete decision at 18 is also offered.
 */
export function pendingSteps(_me: Me, profile: Profile, consents: Consent[]): StepId[] {
  const steps: StepId[] = [];
  if (!profile.birthDate || (!profile.isMinor && !profile.nif)) steps.push('profile');
  if (profile.isMinor && !profile.guardian) steps.push('guardian');
  if (profile.guardianDecisionPending) steps.push('decision');
  if (consents.some((c) => c.required && c.granted !== true)) steps.push('consents');
  return steps;
}

export const COMPLETE_PROFILE_PATH = '/cuenta/completar';

/** True when the account area should nudge the user: incomplete profile or a pending keep/delete decision at 18. */
export function needsAttention(
  profile: Pick<Profile, 'profileComplete' | 'guardianDecisionPending'>,
): boolean {
  return !profile.profileComplete || profile.guardianDecisionPending;
}
