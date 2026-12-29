import { describe, expect, it, vi } from 'vitest';
import {
  clearCachedState,
  HEADER_CACHE_KEY,
  HEADER_CACHE_TTL_MS,
  readCachedState,
  resolveHeaderState,
  visibilityFor,
  writeCachedState,
  type HeaderInfo,
  type SessionAnswer,
  type StorageLike,
} from './header-state';
import { ApiRequestError } from './http';

function memoryStorage(): StorageLike & { data: Map<string, string> } {
  const data = new Map<string, string>();
  return {
    data,
    getItem: (k) => data.get(k) ?? null,
    setItem: (k, v) => void data.set(k, v),
    removeItem: (k) => void data.delete(k),
  };
}

const none = {
  gallery: false,
  membersMenu: false,
  guestLinks: false,
  account: false,
  join: false,
  panel: false,
};

describe('visibilityFor', () => {
  it('shows nothing auth-dependent while unknown', () => {
    expect(visibilityFor(null)).toEqual(none);
    expect(visibilityFor(null, true)).toEqual(none);
  });
  it('signed out: Acceder/Registro and Hazte socio', () => {
    expect(visibilityFor('anonymous')).toEqual({ ...none, guestLinks: true, join: true });
  });
  it('signed out never gets the Panel button, whatever the flag says', () => {
    expect(visibilityFor('anonymous', true).panel).toBe(false);
  });
  it('signed in, not member: Mi cuenta and Hazte socio, no members items', () => {
    expect(visibilityFor('user')).toEqual({ ...none, account: true, join: true });
  });
  it('member: Galería, Área socios and Mi cuenta, no Hazte socio', () => {
    expect(visibilityFor('member')).toEqual({
      ...none,
      gallery: true,
      membersMenu: true,
      account: true,
    });
  });
  it('board (not member): Panel + Mi cuenta + Hazte socio', () => {
    expect(visibilityFor('user', true)).toEqual({
      ...none,
      account: true,
      join: true,
      panel: true,
    });
  });
  it('board + member: Panel, Área socios, Galería, no Hazte socio', () => {
    expect(visibilityFor('member', true)).toEqual({
      ...none,
      gallery: true,
      membersMenu: true,
      account: true,
      panel: true,
    });
  });
});

const info = (state: HeaderInfo['state'], showAdminPanel = false): HeaderInfo => ({
  state,
  showAdminPanel,
});

describe('sessionStorage cache', () => {
  it('is versioned (v3)', () => {
    expect(HEADER_CACHE_KEY).toBe('ams.header.v3');
  });
  it('ignores a v1 entry', () => {
    const storage = memoryStorage();
    storage.setItem('ams.header.v1', JSON.stringify({ state: 'member', at: 1 }));
    expect(readCachedState(storage, 2)).toBeNull();
  });
  it('round-trips and expires after the TTL', () => {
    const storage = memoryStorage();
    writeCachedState(info('member', true), storage, 1000);
    expect(readCachedState(storage, 1000 + HEADER_CACHE_TTL_MS - 1)).toEqual(info('member', true));
    expect(readCachedState(storage, 1000 + HEADER_CACHE_TTL_MS)).toBeNull();
    expect(storage.data.has(HEADER_CACHE_KEY)).toBe(false); // expired entry is dropped
  });
  it('a missing panel flag reads as false', () => {
    const storage = memoryStorage();
    storage.setItem(HEADER_CACHE_KEY, JSON.stringify({ state: 'user', at: 1 }));
    expect(readCachedState(storage, 2)).toEqual(info('user', false));
  });
  it('ignores garbage and entries from the future', () => {
    const storage = memoryStorage();
    storage.setItem(HEADER_CACHE_KEY, 'not json');
    expect(readCachedState(storage, 1)).toBeNull();
    storage.setItem(HEADER_CACHE_KEY, JSON.stringify({ state: 'admin', at: 1 }));
    expect(readCachedState(storage, 2)).toBeNull();
    storage.setItem(HEADER_CACHE_KEY, JSON.stringify({ state: 'member', at: 5000 }));
    expect(readCachedState(storage, 10)).toBeNull();
  });
  it('is cleared on login/logout', () => {
    const storage = memoryStorage();
    writeCachedState(info('anonymous'), storage, 1);
    clearCachedState(storage);
    expect(readCachedState(storage, 2)).toBeNull();
  });
  it('works without storage', () => {
    expect(readCachedState(null)).toBeNull();
    expect(() => writeCachedState(info('user'), null)).not.toThrow();
    expect(() => clearCachedState(null)).not.toThrow();
  });
});

describe('resolveHeaderState', () => {
  const now = () => 1000;
  const me = (body: Omit<SessionAnswer, 'signedIn'> = {}) =>
    vi.fn().mockResolvedValue({ signedIn: true, ...body });

  it('maps the session + membership and caches both together', async () => {
    const storage = memoryStorage();
    const fetchSession = me({ showAdminPanel: true });
    const fetchMembership = vi.fn().mockResolvedValue({ isMember: true });
    const deps = { fetchSession, fetchMembership, storage, now };
    expect(await resolveHeaderState(deps)).toEqual(info('member', true));
    expect(await resolveHeaderState(deps)).toEqual(info('member', true));
    expect(fetchSession).toHaveBeenCalledTimes(1); // second call served from the cache
    expect(fetchMembership).toHaveBeenCalledTimes(1);
  });

  it('keeps the child account a guardian acts on and whether there are wards, cached too', async () => {
    const storage = memoryStorage();
    const fetchSession = me({ actingName: 'Lucía', hasWards: true });
    const deps = {
      fetchSession,
      fetchMembership: vi.fn().mockResolvedValue({ isMember: false }),
      storage,
      now,
    };
    const expected = { ...info('user', false), actingName: 'Lucía', hasWards: true };
    expect(await resolveHeaderState(deps)).toEqual(expected);
    expect(await resolveHeaderState(deps)).toEqual(expected);
    expect(fetchSession).toHaveBeenCalledTimes(1);
  });

  it('showAdminPanel absent (older API) means false', async () => {
    const result = await resolveHeaderState({
      fetchSession: me({}),
      fetchMembership: vi.fn().mockResolvedValue({ isMember: false }),
      storage: memoryStorage(),
      now,
    });
    expect(result).toEqual(info('user', false));
  });

  it('signed in without membership', async () => {
    const result = await resolveHeaderState({
      fetchSession: me({ showAdminPanel: true }),
      fetchMembership: vi.fn().mockResolvedValue({ isMember: false }),
      storage: memoryStorage(),
      now,
    });
    expect(result).toEqual(info('user', true));
  });

  it('signedIn: false is signed out, cached, and membership is never requested', async () => {
    const storage = memoryStorage();
    const fetchMembership = vi.fn();
    const fetchSession = vi.fn().mockResolvedValue({ signedIn: false, showAdminPanel: false });
    expect(await resolveHeaderState({ fetchSession, fetchMembership, storage, now })).toEqual(
      info('anonymous'),
    );
    expect(fetchMembership).not.toHaveBeenCalled();
    expect(readCachedState(storage, now())).toEqual(info('anonymous'));
  });

  it('401 on the session call is signed out, cached, and membership is never requested', async () => {
    const storage = memoryStorage();
    const fetchMembership = vi.fn();
    const fetchSession = vi.fn().mockRejectedValue(new ApiRequestError(401));
    expect(await resolveHeaderState({ fetchSession, fetchMembership, storage, now })).toEqual(
      info('anonymous'),
    );
    expect(fetchMembership).not.toHaveBeenCalled();
    expect(readCachedState(storage, now())).toEqual(info('anonymous'));
  });

  it('does not cache other /api/me failures (unknown)', async () => {
    const storage = memoryStorage();
    for (const status of [0, 500]) {
      const fetchSession = vi.fn().mockRejectedValue(new ApiRequestError(status));
      const fetchMembership = vi.fn();
      expect(await resolveHeaderState({ fetchSession, fetchMembership, storage, now })).toBeNull();
    }
    expect(storage.data.size).toBe(0);
  });

  it('membership failure after /api/me: signed-in non-member, not cached', async () => {
    const storage = memoryStorage();
    const result = await resolveHeaderState({
      fetchSession: me({ showAdminPanel: true }),
      fetchMembership: vi.fn().mockRejectedValue(new ApiRequestError(500)),
      storage,
      now,
    });
    expect(result).toEqual(info('user', true));
    expect(storage.data.size).toBe(0);
  });

  it('asks again after the cache was cleared', async () => {
    const storage = memoryStorage();
    const fetchSession = me({});
    const fetchMembership = vi.fn().mockResolvedValue({ isMember: false });
    await resolveHeaderState({ fetchSession, fetchMembership, storage, now });
    clearCachedState(storage);
    await resolveHeaderState({ fetchSession, fetchMembership, storage, now });
    expect(fetchSession).toHaveBeenCalledTimes(2);
  });
});
