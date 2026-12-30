import { describe, expect, it } from 'vitest';
import { ageLabel, fullName, guardianError, tokenFrom } from './guardians';

describe('guardians helpers', () => {
  it('maps known error codes to Spanish and falls back otherwise', () => {
    expect(guardianError('ward_adult', 'x')).toBe(
      'Solo puedes añadir cuentas de menores de 18 años.',
    );
    expect(guardianError('acting_as_ward', 'x')).toBe('Vuelve a tu cuenta para hacer esto.');
    expect(guardianError('not_adult', 'x')).toMatch(/18 años/);
    expect(guardianError('something_else', 'fallback')).toBe('fallback');
    expect(guardianError(undefined, 'fallback')).toBe('fallback');
  });

  it('joins names and labels ages', () => {
    expect(fullName({ firstName: 'Lucía', lastName: 'García' })).toBe('Lucía García');
    expect(ageLabel(null)).toBeNull();
    expect(ageLabel(1)).toBe('1 año');
    expect(ageLabel(10)).toBe('10 años');
  });

  it('reads the token from the query string, refusing absurd lengths', () => {
    expect(tokenFrom('?token=abc')).toBe('abc');
    expect(tokenFrom('')).toBeNull();
    expect(tokenFrom(`?token=${'a'.repeat(201)}`)).toBeNull();
  });
});
