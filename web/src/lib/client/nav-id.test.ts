import { describe, expect, it } from 'vitest';
import { navId } from './nav-id';

describe('navId', () => {
  it('makes one valid id from a label with spaces and accents', () => {
    expect(navId('Liga AMS')).toBe('nav-liga-ams');
    expect(navId('Información útil')).toBe('nav-informacion-util');
    expect(navId('Speedcubing')).toBe('nav-speedcubing');
    expect(navId('Liga AMS')).not.toMatch(/\s/);
  });
});
