import { describe, expect, it } from 'vitest';
import { needsAttention, pendingSteps } from './profile-steps';
import type { Consent, Me, Profile } from './types';

const me: Me = {
  id: '1',
  username: 'a.b',
  firstName: 'A',
  lastName: 'B',
  loginEmail: 'a@b.es',
  emailConfirmed: true,
  contactEmail: null,
  birthDate: '2000-01-01',
  wcaId: null,
  createdAt: '2026-01-01T00:00:00Z',
};
const profile: Profile = {
  nif: '12345678Z',
  phone: '600000000',
  birthDate: '2000-01-01',
  isMinor: false,
  isUnder14: false,
  profileComplete: true,
  guardian: null,
  guardianDecisionPending: false,
};
const consent = (over: Partial<Consent>): Consent => ({
  type: 'data_processing',
  granted: true,
  textVersion: 'v1',
  text: '',
  givenAt: null,
  givenByGuardian: false,
  required: true,
  editableByUser: true,
  ...over,
});

describe('pendingSteps', () => {
  it('is empty for a complete adult', () => {
    expect(pendingSteps(me, profile, [consent({})])).toEqual([]);
  });

  it('asks for the birth date, the NIF of an adult and required consents; the phone is optional', () => {
    expect(
      pendingSteps(me, { ...profile, birthDate: null, nif: null, phone: null }, [
        consent({ granted: null }),
      ]),
    ).toEqual(['profile', 'consents']);
    expect(pendingSteps(me, { ...profile, nif: null }, [consent({})])).toEqual(['profile']);
    expect(pendingSteps(me, { ...profile, phone: null }, [consent({})])).toEqual([]);
  });

  it('asks for guardian data for minors and the keep/delete decision at 18', () => {
    expect(pendingSteps(me, { ...profile, isMinor: true, nif: null }, [])).toEqual(['guardian']);
    expect(pendingSteps(me, { ...profile, guardianDecisionPending: true }, [])).toEqual([
      'decision',
    ]);
  });

  it('keeps a required consent pending even while the guardian must answer it', () => {
    expect(
      pendingSteps(me, { ...profile, isMinor: true, isUnder14: true }, [
        consent({ granted: null, editableByUser: false }),
      ]),
    ).toEqual(['guardian', 'consents']);
  });
});

describe('needsAttention', () => {
  it('is true for an incomplete profile or a pending decision', () => {
    expect(needsAttention({ profileComplete: true, guardianDecisionPending: false })).toBe(false);
    expect(needsAttention({ profileComplete: false, guardianDecisionPending: false })).toBe(true);
    expect(needsAttention({ profileComplete: true, guardianDecisionPending: true })).toBe(true);
  });
});
