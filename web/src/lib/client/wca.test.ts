import { describe, expect, it, vi } from 'vitest';
import { HEADER_CACHE_KEY, writeCachedState } from './header-state';
import {
  forgetHeaderBeforeWca,
  isWcaAuthorizeUrl,
  isWcaLinkConfirm,
  isWcaSignup,
  looksLikeWcaId,
  wcaErrorFromSearch,
  wcaProfileUrl,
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
    // A child whose guardian linked the WCA has no sign-in of its own yet.
    expect(wcaErrorFromSearch('?wca_error=wca_no_own_access')).toMatch(/acceso propio/);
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

describe('forgetHeaderBeforeWca', () => {
  it('drops the cached header state so the menu asks again after the WCA round trip', () => {
    const store = new Map<string, string>();
    const storage = {
      getItem: (k: string) => store.get(k) ?? null,
      setItem: (k: string, v: string) => void store.set(k, v),
      removeItem: (k: string) => void store.delete(k),
    };
    vi.stubGlobal('sessionStorage', storage);
    try {
      writeCachedState({ state: 'anonymous', showAdminPanel: false });
      expect(store.has(HEADER_CACHE_KEY)).toBe(true);
      forgetHeaderBeforeWca();
      expect(store.has(HEADER_CACHE_KEY)).toBe(false);
    } finally {
      vi.unstubAllGlobals();
    }
  });
});

describe('link confirmation and profile', () => {
  it('detects the confirmation step and builds the WCA profile link', () => {
    expect(isWcaLinkConfirm('?tab=acceso&wca=confirm')).toBe(true);
    expect(isWcaLinkConfirm('?tab=acceso')).toBe(false);
    expect(wcaProfileUrl('2015GARC01')).toBe(
      'https://www.worldcubeassociation.org/persons/2015GARC01',
    );
  });
});
