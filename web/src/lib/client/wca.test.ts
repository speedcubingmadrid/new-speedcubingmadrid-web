import { describe, expect, it } from 'vitest';
import {
  isWcaAuthorizeUrl,
  isWcaSignup,
  looksLikeWcaId,
  wcaErrorFromSearch,
  wcaStartUrl,
} from './wca';

describe('wca', () => {
  it('recognises WCA IDs typed in the login field', () => {
    expect(looksLikeWcaId('2015GARC01')).toBe(true);
    expect(looksLikeWcaId(' 2015garc01 ')).toBe(true);
    expect(looksLikeWcaId('ana@example.com')).toBe(false);
    expect(looksLikeWcaId('2015GAR01')).toBe(false);
    expect(looksLikeWcaId('2015GARC011')).toBe(false);
  });

  it('builds the start URL with a sanitised return URL', () => {
    expect(wcaStartUrl()).toBe('/api/auth/wca/start');
    expect(wcaStartUrl('/cuenta?tab=socio')).toBe(
      '/api/auth/wca/start?returnUrl=%2Fcuenta%3Ftab%3Dsocio',
    );
    expect(wcaStartUrl('https://evil.example/')).toBe('/api/auth/wca/start?returnUrl=%2Fcuenta');
  });

  it('maps callback errors to Spanish messages, unknown codes to the generic one', () => {
    expect(wcaErrorFromSearch('?wca_error=cancelled')).toMatch(/cancelado/);
    expect(wcaErrorFromSearch('?wca_error=whatever')).toMatch(/No hemos podido/);
    expect(wcaErrorFromSearch('?returnUrl=%2F')).toBeNull();
  });

  it('detects the WCA sign-up page', () => {
    expect(isWcaSignup('?wca=1')).toBe(true);
    expect(isWcaSignup('')).toBe(false);
  });
});

describe('isWcaAuthorizeUrl', () => {
  const origin = 'https://localhost';
  it('accepts the WCA and the local simulator only', () => {
    expect(
      isWcaAuthorizeUrl('https://www.worldcubeassociation.org/oauth/authorize?x=1', origin),
    ).toBe(true);
    expect(isWcaAuthorizeUrl('/api/dev/wca/authorize?x=1', origin)).toBe(true);
    expect(isWcaAuthorizeUrl('/cuenta', origin)).toBe(false);
    expect(isWcaAuthorizeUrl('http://www.worldcubeassociation.org/oauth/authorize', origin)).toBe(
      false,
    );
    expect(isWcaAuthorizeUrl('https://worldcubeassociation.org.evil.example/', origin)).toBe(false);
    expect(isWcaAuthorizeUrl('javascript:alert(1)', origin)).toBe(false);
  });
});
