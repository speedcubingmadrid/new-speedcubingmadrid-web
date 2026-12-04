import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

// Parses tokens.css and asserts WCAG AA (4.5:1) for every text/background pair the site uses.
// When a component starts using a new pair, add it here.

const css = readFileSync(new URL('./tokens.css', import.meta.url), 'utf8');
const rootBlock = /:root\s*{([^}]*)}/.exec(css)?.[1] ?? '';
const tokens = new Map<string, string>();
for (const m of rootBlock.matchAll(/--([\w-]+):\s*(#[0-9a-fA-F]{6})\s*;/g)) {
  tokens.set(m[1] as string, (m[2] as string).toLowerCase());
}

function token(name: string): string {
  const v = tokens.get(name);
  if (!v) throw new Error(`Token --${name} not found in tokens.css`);
  return v;
}

function luminance(hex: string): number {
  const channels = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16) / 255);
  const [r, g, b] = channels.map((v) =>
    v <= 0.03928 ? v / 12.92 : ((v + 0.055) / 1.055) ** 2.4,
  ) as [number, number, number];
  return 0.2126 * r + 0.7152 * g + 0.0722 * b;
}

function contrast(a: string, b: string): number {
  const [hi, lo] = [luminance(a), luminance(b)].sort((x, y) => y - x) as [number, number];
  return (hi + 0.05) / (lo + 0.05);
}

// [foreground token, background token, where it is used]
const PAIRS: [string, string, string][] = [
  ['color-text', 'color-bg', 'body text'],
  ['color-text', 'color-surface', 'text in cards, skeletons'],
  ['color-text', 'color-field-bg', 'hints and counters inside the form box'],
  ['color-text', 'color-tint', 'text on light blue'],
  ['color-heading', 'color-bg', 'headings and navigation'],
  ['color-heading', 'color-surface', 'headings on grey'],
  ['color-heading', 'color-tint', 'info alert'],
  ['color-heading', 'color-field-bg', 'form labels'],
  ['color-muted', 'color-bg', 'hints and secondary text'],
  ['color-muted', 'color-surface', 'secondary text in cards'],
  ['color-ink', 'color-bg', 'text typed in form fields'],
  ['color-bg', 'color-heading', 'toast and dark buttons (white on heading navy)'],
  ['color-primary-contrast', 'color-primary', 'blue button, page banners, hero'],
  ['color-primary-contrast', 'color-primary-dark', 'blue button on hover'],
  ['color-primary', 'color-bg', 'secondary button, current-page and hover colour, tabs'],
  ['color-primary-dark', 'color-surface', 'submenu item on hover'],
  ['color-primary-dark', 'color-tint', 'secondary button on hover'],
  ['color-link', 'color-bg', 'links (old orange, darkened)'],
  ['color-link-hover', 'color-bg', 'links on hover'],
  ['color-link', 'color-surface', 'links in cards'],
  ['color-link-hover', 'color-field-bg', 'links inside the form box'],
  ['color-link-hover', 'color-surface', 'links in the consent box'],
  ['color-primary-contrast', 'color-red-band', 'home red band (title, text)'],
  ['color-ink', 'color-green-card', 'competition cards'],
  ['color-ink', 'color-orange', 'orange buttons'],
  ['color-ink', 'color-orange-hover', 'orange buttons on hover'],
  ['color-primary-contrast', 'color-brown-band', 'call-to-action band text'],
  ['color-dark-text', 'color-dark', 'footer text and links'],
  ['color-dark-muted', 'color-dark', 'footer secondary text'],
  ['color-orange', 'color-dark', 'footer link hover'],
  ['color-ink', 'color-orange', 'footer Dona button'],
  ['color-menu-text', 'color-menu', 'mobile menu items'],
  ['color-primary-contrast', 'color-menu', 'mobile menu current item and hover'],
  ['color-warning-text', 'color-warning-bg', 'warning notices and staging banner'],
  ['color-danger', 'color-bg', 'error text and danger button'],
  ['color-danger', 'color-surface', 'error text in cards'],
  ['color-danger', 'color-field-bg', 'field errors inside the form box'],
  ['color-danger', 'color-danger-bg', 'error alert'],
  ['color-success', 'color-bg', 'success text'],
  ['color-success', 'color-surface', 'success text in cards'],
  ['color-success', 'color-success-bg', 'success alert'],
];

// Large text only (>= 24px, or >= 18.66px bold): 3:1 is enough (WCAG 1.4.3).
const LARGE_PAIRS: [string, string, string][] = [
  ['color-orange-on-brown', 'color-brown-band', 'call-to-action band heading (36px bold)'],
];

describe('tokens.css contrast, large text (WCAG AA 3:1)', () => {
  it.each(LARGE_PAIRS)('%s on %s (%s)', (fg, bg) => {
    expect(contrast(token(fg), token(bg))).toBeGreaterThanOrEqual(3);
  });
});

describe('tokens.css contrast (WCAG AA 4.5:1)', () => {
  it.each(PAIRS)('%s on %s (%s)', (fg, bg) => {
    expect(contrast(token(fg), token(bg))).toBeGreaterThanOrEqual(4.5);
  });

  it('measures contrast correctly (black on white is 21:1)', () => {
    expect(contrast('#000000', '#ffffff')).toBeCloseTo(21, 5);
  });

  it('defines the six cube sticker colours', () => {
    for (const c of ['blue', 'red', 'green', 'yellow', 'orange', 'white']) {
      expect(tokens.has(`cube-${c}`)).toBe(true);
    }
  });

  it('keeps cube colours out of text: the pale ones would fail AA against white text', () => {
    for (const c of ['yellow', 'orange', 'white']) {
      expect(contrast('#ffffff', token(`cube-${c}`))).toBeLessThan(4.5);
    }
  });
});

function* styleFiles(dir: string): Generator<string> {
  for (const name of readdirSync(dir)) {
    const p = join(dir, name);
    if (statSync(p).isDirectory()) yield* styleFiles(p);
    else if (/\.(css|astro|tsx)$/.test(name)) yield p;
  }
}

describe('cube tokens are decorative only', () => {
  it('no stylesheet uses a --cube-* token as a text colour', () => {
    const offenders: string[] = [];
    for (const file of styleFiles(fileURLToPath(new URL('..', import.meta.url)))) {
      if (file.endsWith('tokens.css')) continue;
      const text = readFileSync(file, 'utf8');
      if (/(^|[\s;{])color:\s*var\(--cube-/m.test(text)) offenders.push(file);
    }
    expect(offenders).toEqual([]);
  });
});

describe('photo overlays: white title text over the worst case (a pure white photo pixel)', () => {
  const alpha = Number(/--overlay-alpha:\s*([\d.]+)\s*;/.exec(rootBlock)?.[1]);
  const overlays = [...tokens.keys()].filter((k) => k.startsWith('overlay-'));

  it('declares an alpha and one overlay per banner', () => {
    expect(alpha).toBeGreaterThan(0);
    expect(alpha).toBeLessThanOrEqual(1);
    expect(overlays.sort()).toEqual([
      'overlay-blog',
      'overlay-contacto',
      'overlay-eventos',
      'overlay-home',
      'overlay-speedcubing',
    ]);
  });

  it.each(['home', 'speedcubing', 'contacto', 'blog', 'eventos'])(
    'overlay-%s keeps white text at 4.5:1 over white',
    (name) => {
      const hex = token(`overlay-${name}`);
      const channels = [1, 3, 5].map((i) => parseInt(hex.slice(i, i + 2), 16));
      const composite = channels.map((c) => Math.round(alpha * c + (1 - alpha) * 255));
      const blended = `#${composite.map((c) => c.toString(16).padStart(2, '0')).join('')}`;
      expect(contrast('#ffffff', blended)).toBeGreaterThanOrEqual(4.5);
    },
  );
});
