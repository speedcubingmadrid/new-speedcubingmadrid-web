import { describe, expect, it } from 'vitest';
import {
  ageBand,
  ageOn,
  buildRegisterBody,
  firstStepWithErrors,
  madridToday,
  stepOfField,
  validateStep,
  type ConsentTextInfo,
  type RegisterValues,
} from './registration';

const TODAY = '2026-06-15';
const base: RegisterValues = {
  firstName: 'Ana',
  lastName: 'Gil',
  email: 'ana@example.es',
  password: 'x'.repeat(12),
  birthDate: '2000-01-01',
  nif: '12345678Z',
  guardianFullName: '',
  guardianNif: '',
  guardianEmail: '',
  guardianPhone: '',
};
const texts: ConsentTextInfo[] = [
  { type: 'data_processing', textVersion: 'v1', text: 't', required: true },
  { type: 'telegram', textVersion: 'v1', text: 't', required: false },
];

describe('age on the Madrid calendar date', () => {
  it('counts completed years', () => {
    expect(ageOn('2008-06-15', TODAY)).toBe(18);
    expect(ageOn('2008-06-16', TODAY)).toBe(17);
    expect(ageOn('2012-06-16', TODAY)).toBe(13);
    expect(ageOn('2012-06-15', TODAY)).toBe(14);
  });

  it('ages 29 February birthdays on 1 March in non-leap years', () => {
    expect(ageOn('2008-02-29', '2026-02-28')).toBe(17);
    expect(ageOn('2008-02-29', '2026-03-01')).toBe(18);
  });

  it('rejects impossible, future and too old dates', () => {
    expect(ageOn('2026-02-30', TODAY)).toBeNull();
    expect(ageOn('2026-06-16', TODAY)).toBeNull();
    expect(ageOn('1899-12-31', TODAY)).toBeNull();
    expect(ageOn('nope', TODAY)).toBeNull();
  });

  it('bands', () => {
    expect(ageBand('2015-01-01', TODAY)).toMatchObject({ isMinor: true, isUnder14: true });
    expect(ageBand('2010-01-01', TODAY)).toMatchObject({ isMinor: true, isUnder14: false });
    expect(ageBand('2000-01-01', TODAY)).toMatchObject({ isMinor: false, isUnder14: false });
  });

  it('madridToday uses the Madrid calendar, not UTC', () => {
    expect(madridToday(new Date('2026-06-15T22:30:00Z'))).toBe('2026-06-16');
    expect(madridToday(new Date('2026-12-31T22:59:00Z'))).toBe('2026-12-31');
  });
});

describe('validateStep', () => {
  it('checks the account step', () => {
    expect(validateStep('cuenta', base, TODAY)).toEqual({});
    const errors = validateStep('cuenta', { ...base, email: 'nope', password: 'short' }, TODAY);
    expect(errors).toMatchObject({ email: 'email_invalid', password: 'password_too_short' });
  });

  it('needs a birth date and does not ask the guardian of an adult', () => {
    expect(validateStep('datos', { ...base, birthDate: '' }, TODAY)).toEqual({
      birthDate: 'birth_date_required',
    });
    expect(validateStep('datos', { ...base, birthDate: '2030-01-01' }, TODAY).birthDate).toBe(
      'birth_date_future',
    );
    expect(validateStep('datos', base, TODAY)).toEqual({});
  });

  it('requires the NIF from 18 only, unless it is already on file', () => {
    expect(validateStep('datos', { ...base, nif: ' ' }, TODAY)).toEqual({ nif: 'nif_required' });
    expect(validateStep('datos', { ...base, nif: '' }, TODAY, { nif: true })).toEqual({});
    const minor = {
      ...base,
      nif: '',
      birthDate: '2012-01-01',
      guardianFullName: 'Marta Gómez',
      guardianNif: '12345678Z',
      guardianEmail: 'marta@example.es',
    };
    expect(validateStep('datos', minor, TODAY)).toEqual({});
    expect(stepOfField('nif')).toBe('datos');
  });

  it('requires the guardian block below 18', () => {
    const minor = { ...base, birthDate: '2012-01-01' };
    const errors = validateStep('datos', minor, TODAY);
    expect(errors).toMatchObject({
      guardianFullName: 'guardian_name_required',
      guardianNif: 'guardian_nif_required',
      guardianEmail: 'guardian_email_required',
    });
    const incomplete = validateStep('datos', { ...minor, guardianFullName: 'Marta' }, TODAY);
    expect(incomplete.guardianFullName).toBe('guardian_name_incomplete');
    const ok = {
      ...minor,
      guardianFullName: 'Marta Gómez',
      guardianNif: '12345678Z',
      guardianEmail: 'marta@example.es',
    };
    expect(validateStep('datos', ok, TODAY)).toEqual({});
  });
});

describe('step mapping', () => {
  it('maps server fields to steps', () => {
    expect(stepOfField('email')).toBe('cuenta');
    expect(stepOfField('birthDate')).toBe('datos');
    expect(stepOfField('guardian.nif')).toBe('datos');
    expect(stepOfField('guardian')).toBe('datos');
    expect(stepOfField('consents')).toBe('consentimientos');
    expect(firstStepWithErrors(['consents', 'birthDate'])).toBe('datos');
    expect(firstStepWithErrors(['consents', 'password'])).toBe('cuenta');
    expect(firstStepWithErrors([])).toBeNull();
  });
});

describe('buildRegisterBody', () => {
  it('sends no guardian for adults and every consent answer', () => {
    const body = buildRegisterBody(
      { ...base, guardianFullName: 'Ignored Person' },
      texts,
      { data_processing: true },
      'altcha',
      TODAY,
    );
    expect(body.guardian).toBeNull();
    expect(body.consents).toEqual([
      { type: 'data_processing', granted: true, textVersion: 'v1' },
      { type: 'telegram', granted: false, textVersion: 'v1' },
    ]);
    expect(body.altcha).toBe('altcha');
  });

  it('sends the trimmed guardian for minors', () => {
    const body = buildRegisterBody(
      {
        ...base,
        birthDate: '2012-01-01',
        guardianFullName: ' Marta Gómez ',
        guardianNif: ' 12345678Z ',
        guardianEmail: 'marta@example.es',
        guardianPhone: ' ',
      },
      texts,
      {},
      'a',
      TODAY,
    );
    expect(body.guardian).toEqual({
      fullName: 'Marta Gómez',
      nif: '12345678Z',
      email: 'marta@example.es',
      phone: null,
    });
  });
});
