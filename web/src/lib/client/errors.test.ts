import { describe, expect, it } from 'vitest';
import {
  GENERIC_MESSAGE,
  NETWORK_MESSAGE,
  RATE_LIMIT_MESSAGE,
  SESSION_EXPIRED_MESSAGE,
  describeRequestError,
  fieldMessages,
  messageForCode,
} from './errors';
import { ApiRequestError } from './http';

describe('error messages', () => {
  it('maps known codes and falls back for unknown ones', () => {
    expect(messageForCode('password_too_short')).toContain('12');
    expect(messageForCode('PasswordBreached')).toContain('filtraciones');
    expect(messageForCode('something_new')).toBe('Revisa este campo.');
    expect(messageForCode(undefined)).toBe('Revisa este campo.');
  });

  it('takes the first message per field', () => {
    expect(fieldMessages({ email: ['email_invalid', 'email_too_long'], x: ['nope'] })).toEqual({
      email: 'El correo electrónico no es válido.',
      x: 'Revisa este campo.',
    });
  });

  it('describes request errors', () => {
    expect(describeRequestError(new ApiRequestError(0))).toBe(NETWORK_MESSAGE);
    expect(describeRequestError(new ApiRequestError(429))).toBe(RATE_LIMIT_MESSAGE);
    expect(describeRequestError(new ApiRequestError(401))).toBe(SESSION_EXPIRED_MESSAGE);
    expect(describeRequestError(new ApiRequestError(401, { code: 'invalid_credentials' }))).toBe(
      'Correo o contraseña incorrectos.',
    );
    expect(describeRequestError(new ApiRequestError(500))).toBe(GENERIC_MESSAGE);
    expect(describeRequestError(new Error('x'), 'fallback')).toBe('fallback');
  });
});

describe('registration codes', () => {
  it('has Spanish messages for the new codes', () => {
    expect(messageForCode('data_processing_required')).toMatch(/tratamiento/);
    expect(messageForCode('birth_date_invalid')).not.toBe(messageForCode('unknown_code'));
  });
});
