import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { showToast, TOAST_DURATION_MS, UNAVAILABLE_MESSAGE } from './toast';

interface FakeEl {
  className: string;
  textContent: string;
  removed: boolean;
  remove(): void;
}

// Minimal DOM stand-in (no jsdom in the project): enough for the live region and one toast element.
function fakeDocument() {
  const children: FakeEl[] = [];
  const region = {
    textContent: 'x',
    append(el: FakeEl) {
      children.push(el);
    },
  };
  const doc = {
    getElementById: (id: string) => (id === 'toast-region' ? region : null),
    createElement: (): FakeEl => {
      const el: FakeEl = {
        className: '',
        textContent: '',
        removed: false,
        remove() {
          el.removed = true;
        },
      };
      return el;
    },
  };
  return { doc: doc as unknown as Document, children };
}

describe('showToast', () => {
  beforeEach(() => vi.useFakeTimers());
  afterEach(() => vi.useRealTimers());

  it('shows the default message and removes it after about 4 seconds', () => {
    const { doc, children } = fakeDocument();
    showToast(undefined, undefined, doc);
    expect(children[0]!.textContent).toBe(UNAVAILABLE_MESSAGE);
    expect(children[0]!.className).toBe('toast');
    vi.advanceTimersByTime(TOAST_DURATION_MS - 1);
    expect(children[0]!.removed).toBe(false);
    vi.advanceTimersByTime(1);
    expect(children[0]!.removed).toBe(true);
  });

  it('does nothing without the live region', () => {
    const doc = { getElementById: () => null } as unknown as Document;
    expect(() => showToast('x', 10, doc)).not.toThrow();
  });
});
