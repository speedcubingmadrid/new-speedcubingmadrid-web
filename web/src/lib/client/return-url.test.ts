import { describe, expect, it } from 'vitest';
import {
  isSafeReturnUrl,
  loginUrl,
  postLoginTarget,
  readReturnUrl,
  sameOriginHref,
  sanitizeReturnUrl,
} from './return-url';

describe('returnUrl', () => {
  it.each(['/', '/cuenta', '/cuenta/completar?x=1#a', '/hazte-socio'])('accepts %s', (u) => {
    expect(isSafeReturnUrl(u)).toBe(true);
  });

  it.each([
    '',
    'cuenta',
    '//evil.com',
    '/\\evil.com',
    'https://evil.com',
    'javascript:alert(1)',
    '/a\\b',
    '/a\nb',
    '/' + 'a'.repeat(500),
  ])('rejects %j', (u) => {
    expect(isSafeReturnUrl(u)).toBe(false);
  });

  it('rejects null and undefined', () => {
    expect(isSafeReturnUrl(null)).toBe(false);
    expect(isSafeReturnUrl(undefined)).toBe(false);
  });

  it('falls back', () => {
    expect(sanitizeReturnUrl('//x')).toBe('/cuenta');
    expect(sanitizeReturnUrl('//x', '/')).toBe('/');
    expect(readReturnUrl('?returnUrl=%2Fcuenta%2Fcompletar')).toBe('/cuenta/completar');
    expect(readReturnUrl('?returnUrl=%2F%2Fevil.com')).toBe('/cuenta');
    expect(readReturnUrl('')).toBe('/cuenta');
  });

  it('builds the login URL encoded', () => {
    expect(loginUrl('/cuenta?a=1')).toBe('/acceder?returnUrl=%2Fcuenta%3Fa%3D1');
  });
});

describe('postLoginTarget', () => {
  it('honours an explicit safe returnUrl', () => {
    expect(postLoginTarget('?returnUrl=%2Fsocios', true)).toBe('/socios');
  });
  it('goes to the completion page only without returnUrl and with an incomplete profile', () => {
    expect(postLoginTarget('', true)).toBe('/cuenta/completar');
    expect(postLoginTarget('', false)).toBe('/cuenta');
    expect(postLoginTarget('', null)).toBe('/cuenta');
    expect(postLoginTarget('?returnUrl=https%3A%2F%2Fevil.test', true)).toBe('/cuenta/completar');
  });
});

describe('sameOriginHref', () => {
  const origin = 'https://web.test';
  it('prefixes a safe path with the site origin', () => {
    expect(sameOriginHref('/cuenta/completar?x=1#a', origin)).toBe(
      'https://web.test/cuenta/completar?x=1#a',
    );
  });
  it.each(['//evil.com', 'https://evil.com', 'javascript:alert(1)', '/\\evil.com'])(
    'never leaves the site for %j',
    (path) => {
      expect(sameOriginHref(path, origin)).toBe('https://web.test/cuenta');
    },
  );
});
