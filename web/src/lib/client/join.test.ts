import { describe, expect, it } from 'vitest';
import {
  buildJoinBody,
  initialJoinStep,
  joinNotice,
  resolveJoinSteps,
  type JoinSession,
} from './join';
import type { ConsentTextInfo, RegisterValues } from './registration';
import type { Consent, Me, Profile } from './types';

const me = { id: 'a', firstName: 'Ana' } as Me;
const profile = (over: Partial<Profile> = {}): Profile => ({
  nif: '12345678Z',
  phone: null,
  birthDate: '1990-05-01',
  isMinor: false,
  isUnder14: false,
  profileComplete: true,
  guardian: null,
  guardianDecisionPending: false,
  ...over,
});
const consent = (granted: boolean | null): Consent => ({
  type: 'data_processing',
  granted,
  textVersion: 'v1',
  text: '',
  givenAt: null,
  givenByGuardian: false,
  required: true,
  editableByUser: true,
});
const session = (p: Profile, c: Consent[]): JoinSession => ({ me, profile: p, consents: c });

describe('resolveJoinSteps', () => {
  it('shows every step to an anonymous visitor', () => {
    expect(resolveJoinSteps(null)).toEqual({
      steps: ['cuenta', 'datos', 'consentimientos', 'pago'],
      resume: false,
    });
  });

  it('goes straight to payment for a signed-in user with a complete profile', () => {
    expect(resolveJoinSteps(session(profile(), [consent(true)]))).toEqual({
      steps: ['pago'],
      resume: true,
    });
  });

  it('asks only for what is missing when signed in', () => {
    expect(resolveJoinSteps(session(profile({ birthDate: null }), [consent(true)])).steps).toEqual([
      'datos',
      'pago',
    ]);
    expect(resolveJoinSteps(session(profile(), [consent(null)])).steps).toEqual([
      'consentimientos',
      'pago',
    ]);
    expect(
      resolveJoinSteps(session(profile({ isMinor: true, guardian: null }), [consent(true)])).steps,
    ).toEqual(['datos', 'pago']);
    expect(resolveJoinSteps(session(profile({ birthDate: null }), [consent(false)])).steps).toEqual(
      ['datos', 'consentimientos', 'pago'],
    );
  });
});

describe('initialJoinStep', () => {
  it('honours ?step=pago only when nothing is missing', () => {
    const ready = resolveJoinSteps(session(profile(), [consent(true)]));
    expect(initialJoinStep(ready, 'pago')).toBe('pago');
    expect(initialJoinStep(ready, null)).toBe('pago');
    const missing = resolveJoinSteps(session(profile({ birthDate: null }), [consent(true)]));
    expect(initialJoinStep(missing, 'pago')).toBe('datos');
    expect(initialJoinStep(resolveJoinSteps(null), 'pago')).toBe('cuenta');
    expect(initialJoinStep(resolveJoinSteps(null), null)).toBe('cuenta');
  });
});

describe('buildJoinBody', () => {
  const values: RegisterValues = {
    firstName: ' Ana ',
    lastName: 'Pérez',
    email: 'ana@example.com',
    password: 'una frase muy larga',
    birthDate: '2015-01-01',
    nif: '',
    guardianFullName: 'Luis Pérez',
    guardianNif: '12345678Z',
    guardianEmail: 'luis@example.com',
    guardianPhone: ' ',
  };
  const texts: ConsentTextInfo[] = [
    { type: 'data_processing', textVersion: 'v1', text: '', required: true },
    { type: 'newsletter', textVersion: 'v2', text: '', required: false },
  ];
  const granted = { data_processing: true };
  const today = '2026-11-20';

  it('sends the whole registration plus ALTCHA when anonymous', () => {
    const body = buildJoinBody(values, texts, granted, { altcha: 'tok', profile: null }, today);
    expect(body).toMatchObject({
      firstName: 'Ana',
      email: 'ana@example.com',
      birthDate: '2015-01-01',
      altcha: 'tok',
      guardian: { fullName: 'Luis Pérez', phone: null },
    });
    expect(body.consents).toEqual([
      { type: 'data_processing', granted: true, textVersion: 'v1' },
      { type: 'newsletter', granted: false, textVersion: 'v2' },
    ]);
  });

  it('sends no guardian for an adult, but the NIF', () => {
    const adult = { ...values, birthDate: '1990-01-01', nif: '12345678Z' };
    const body = buildJoinBody(adult, texts, granted, { altcha: 'x', profile: null }, today);
    expect(body.guardian).toBeNull();
    expect(body.nif).toBe('12345678Z');
  });

  it('sends only what is missing when signed in', () => {
    const adult = buildJoinBody(
      values,
      texts,
      granted,
      { altcha: null, profile: profile({ birthDate: '1990-01-01' }) },
      today,
    );
    expect(Object.keys(adult)).toEqual(['consents']);

    const minor = buildJoinBody(
      values,
      texts,
      granted,
      { altcha: null, profile: profile({ birthDate: '2015-01-01', isMinor: true }) },
      today,
    );
    expect(minor.guardian?.fullName).toBe('Luis Pérez');
    expect(minor.birthDate).toBeUndefined();

    const noBirth = buildJoinBody(
      { ...values, birthDate: '1990-01-01' },
      texts,
      granted,
      { altcha: null, profile: profile({ birthDate: null }) },
      today,
    );
    expect(noBirth.birthDate).toBe('1990-01-01');

    const noNif = buildJoinBody(
      { ...values, nif: ' 12345678z ' },
      texts,
      granted,
      { altcha: null, profile: profile({ birthDate: '1990-01-01', nif: null }) },
      today,
    );
    expect(noNif.nif).toBe('12345678z');
  });
});

describe('joinNotice', () => {
  it('links to the login for account_exists and to the account for already_member', () => {
    expect(joinNotice('account_exists')?.link?.href).toBe('/acceder?returnUrl=%2Fhazte-socio');
    expect(joinNotice('already_member')?.link?.href).toBe('/cuenta?tab=socio');
    expect(joinNotice('other')).toBeNull();
  });
});
