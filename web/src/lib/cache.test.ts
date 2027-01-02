import { describe, expect, it } from 'vitest';
import {
  CACHE_TTL_MS,
  cacheGet,
  cachePurge,
  cacheSet,
  isCacheableRequest,
  isPersonalPath,
  isPurgeAuthorized,
} from './cache';

const entry = { status: 200, headers: [] as [string, string][], body: new ArrayBuffer(1) };

describe('micro-cache', () => {
  it('expires entries after the TTL and purges', () => {
    cacheSet('/a', entry, 1000);
    expect(cacheGet('/a', 1000 + CACHE_TTL_MS - 1)).toBeDefined();
    expect(cacheGet('/a', 1000 + CACHE_TTL_MS)).toBeUndefined();
    cacheSet('/b', entry);
    expect(cachePurge()).toBeGreaterThanOrEqual(1);
    expect(cacheGet('/b')).toBeUndefined();
  });

  it('only caches anonymous GET content requests', () => {
    expect(isCacheableRequest('GET', '/', false)).toBe(true);
    expect(isCacheableRequest('GET', '/', true)).toBe(false);
    expect(isCacheableRequest('POST', '/', false)).toBe(false);
    expect(isCacheableRequest('GET', '/api/x', false)).toBe(false);
  });

  it.each([
    '/acceder',
    '/registro',
    '/recuperar',
    '/confirmar-correo',
    '/cuenta',
    '/cuenta/completar',
    '/hazte-socio',
    '/hazte-socio/gracias',
    '/area-socios/documentos',
    '/area-socios/cancelar',
    '/galerias',
    '/galerias/open-de-madrid-2027',
  ])('never caches personal page %s', (path) => {
    expect(isPersonalPath(path)).toBe(true);
    expect(isCacheableRequest('GET', path, false)).toBe(false);
  });

  it('does not treat look-alike public paths as personal', () => {
    expect(isPersonalPath('/cuentas-claras')).toBe(false);
    expect(isCacheableRequest('GET', '/contacto', false)).toBe(true);
  });

  it('authorises the purge only with the right secret', () => {
    expect(isPurgeAuthorized(undefined, 'Bearer x')).toBe(false);
    expect(isPurgeAuthorized('', 'Bearer ')).toBe(false);
    expect(isPurgeAuthorized('s3cret', null)).toBe(false);
    expect(isPurgeAuthorized('s3cret', 'Bearer wrong')).toBe(false);
    expect(isPurgeAuthorized('s3cret', 'Bearer s3cret')).toBe(true);
  });
});
