import { describe, expect, it } from 'vitest';
import {
  COOKIE_NOTICE_KEY,
  installCookieNotice,
  rememberCookieNotice,
  shouldShowCookieNotice,
} from './cookie-notice';

function memory(): Storage {
  const data = new Map<string, string>();
  return {
    getItem: (k: string) => data.get(k) ?? null,
    setItem: (k: string, v: string) => void data.set(k, v),
    removeItem: (k: string) => void data.delete(k),
    clear: () => data.clear(),
    key: () => null,
    get length() {
      return data.size;
    },
  };
}

describe('cookie notice', () => {
  it('shows until dismissed, then stays hidden', () => {
    const store = memory();
    expect(shouldShowCookieNotice(store)).toBe(true);
    rememberCookieNotice(store);
    expect(store.getItem(COOKIE_NOTICE_KEY)).toBe('1');
    expect(shouldShowCookieNotice(store)).toBe(false);
  });

  it('shows when storage is missing or throws', () => {
    expect(shouldShowCookieNotice(null)).toBe(true);
    const broken = {
      getItem: () => {
        throw new Error('blocked');
      },
      setItem: () => {
        throw new Error('blocked');
      },
    };
    expect(shouldShowCookieNotice(broken)).toBe(true);
    expect(() => rememberCookieNotice(broken)).not.toThrow();
  });

  it('unhides the notice and closes it with the button', () => {
    // Minimal DOM stand-in (no jsdom in the project): the notice element and its button.
    let onClick: (() => void) | undefined;
    const button = { addEventListener: (_: string, handler: () => void) => (onClick = handler) };
    const notice = { hidden: true, querySelector: () => button };
    const doc = { getElementById: (id: string) => (id === 'cookie-notice' ? notice : null) };
    const store = memory();

    installCookieNotice(doc as unknown as Document, store);
    expect(notice.hidden).toBe(false);
    onClick?.();
    expect(notice.hidden).toBe(true);
    expect(shouldShowCookieNotice(store)).toBe(false);

    notice.hidden = true;
    installCookieNotice(doc as unknown as Document, store);
    expect(notice.hidden).toBe(true);
  });
});
