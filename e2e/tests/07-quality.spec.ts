import AxeBuilder from '@axe-core/playwright';
import type { Page } from '@playwright/test';
import { createCompleteAccount, loginViaApi } from '../helpers/accounts';
import { birthDateForAge } from '../helpers/env';
import { expect, test } from '../helpers/fixtures';

// Quality checks of the public web (docs/technical/e2e-tests.md): accessibility (axe), no third parties, no cookies,
// no horizontal scroll. The auto `consoleGuard` fixture also fails on CSP violations (JSON-LD included).

/** Indexable public pages (the sitemap list plus a post and a category). */
const PUBLIC_PAGES = [
  '/',
  '/speedcubing',
  '/eventos',
  '/socios',
  '/contacto',
  '/documentos',
  '/guia-padres',
  '/blog',
  '/legal/aviso-legal',
  '/legal/privacidad',
];

/** Form pages for anonymous visitors: personal, `noindex`, checked separately for cookies. */
const FORM_PAGES = ['/acceder', '/registro', '/recuperar', '/hazte-socio'];

async function firstPostPath(page: Page): Promise<string> {
  await page.goto('/blog');
  const href = await page.locator('main a[href^="/blog/"]:not([href^="/blog/categoria"]):not([href$=".xml"])').first().getAttribute('href');
  expect(href, 'a blog post link').toBeTruthy();
  return href as string;
}

/** Waits until the header island is hydrated (user bar resolved), so scans and measurements see the final page. */
async function settle(page: Page): Promise<void> {
  await page.waitForLoadState('networkidle');
  await expect(page.locator('nav.nav--js')).toBeVisible();
}

async function seriousViolations(page: Page): Promise<string[]> {
  const results = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze();
  return results.violations
    .filter((v) => v.impact === 'serious' || v.impact === 'critical')
    .map((v) => `${v.id} (${v.impact}): ${v.nodes.map((n) => n.target.join(' ')).join(' | ')}`);
}

test.describe('Accessibility (axe, WCAG 2.1 A/AA)', () => {
  test('main public pages have no serious or critical violations @smoke', async ({ page }) => {
    const pages = [...PUBLIC_PAGES, await firstPostPath(page), '/acceder', '/registro'];
    for (const path of pages) {
      await page.goto(path);
      await settle(page);
      expect(await seriousViolations(page), `axe on ${path}`).toEqual([]);
    }
  });

  test('signed-in /cuenta has no serious or critical violations', async ({ page }) => {
    const account = await createCompleteAccount(page.context().request, { birthDate: birthDateForAge(30) });
    await loginViaApi(page.context().request, account.email, account.password);
    await page.goto('/cuenta');
    await expect(page.getByText(`Hola, ${account.firstName}`)).toBeVisible();
    await settle(page);
    expect(await seriousViolations(page), 'axe on /cuenta').toEqual([]);
  });
});

test.describe('Third parties and cookies', () => {
  test('public pages request nothing outside the site origin @smoke', async ({ page, baseURL }) => {
    const origin = new URL(baseURL as string).origin;
    const foreign: string[] = [];
    page.on('request', (request) => {
      const url = request.url();
      if (url.startsWith('data:') || url.startsWith('blob:') || url.startsWith('about:')) return;
      if (new URL(url).origin !== origin) foreign.push(`${request.method()} ${url}`);
    });
    for (const path of [...PUBLIC_PAGES, ...FORM_PAGES, await firstPostPath(page)]) {
      await page.goto(path);
      await settle(page);
    }
    expect(foreign, 'requests to other origins').toEqual([]);
  });

  test('anonymous public pages set no cookies @smoke', async ({ page, context }) => {
    for (const path of [...PUBLIC_PAGES, await firstPostPath(page)]) {
      await page.goto(path);
      await settle(page);
    }
    expect(await context.cookies(), 'cookies after visiting public pages').toEqual([]);
    // Documented exception: the header caches the anonymous/signed-in visitor state for a few minutes in
    // sessionStorage (key ams.header.v2, tab-scoped, never sent anywhere), and the closed cookie notice is remembered in
    // localStorage (key ams-cookie-notice, set by the e2e config). Nothing else may use web storage.
    const storage = await page.evaluate(() => ({
      local: Object.keys(localStorage),
      session: Object.keys(sessionStorage),
    }));
    expect(storage.local.filter((k) => k !== 'ams-cookie-notice')).toEqual([]);
    expect(storage.session.filter((k) => k !== 'ams.header.v2')).toEqual([]);
  });

  test('anonymous form pages set no cookies either (no antiforgery cookie before submit)', async ({ page, context }) => {
    for (const path of FORM_PAGES) {
      await page.goto(path);
      await settle(page);
    }
    expect(await context.cookies(), 'cookies after visiting form pages').toEqual([]);
  });
});

test.describe('SEO endpoints', () => {
  test('robots.txt and sitemap.xml are served; the home has Organization JSON-LD @smoke', async ({ request, page }) => {
    const robots = await request.get('/robots.txt');
    expect(robots.status()).toBe(200);
    expect(robots.headers()['content-type']).toContain('text/plain');
    const robotsText = await robots.text();
    expect(robotsText).toContain('User-agent: *');
    // Local stack: either Disallow: / (staging) or the production list with the Sitemap line.
    expect(robotsText.includes('Disallow: /\n') || robotsText.includes('Sitemap: ')).toBe(true);

    const sitemap = await request.get('/sitemap.xml');
    expect(sitemap.status()).toBe(200);
    const xml = await sitemap.text();
    expect(xml).toContain('<urlset');
    expect(xml).not.toMatch(/<loc>[^<]*\/(cuenta|admin|area-socios|acceder|registro)[^<]*<\/loc>/);

    await page.goto('/');
    const ld = JSON.parse((await page.locator('script[type="application/ld+json"]').first().textContent()) ?? '{}');
    expect(ld['@type']).toBe('Organization');
    expect(ld.email).toBe('contacto@speedcubingmadrid.org');
    expect(ld.sameAs.length).toBeGreaterThan(0);
  });
});

test.describe('Responsive', () => {
  const widths = [360, 768, 1280];
  for (const width of widths) {
    test(`no horizontal scroll at ${width}px${width === 360 ? ' and the menu button shows @smoke' : ''}`, async ({ page }) => {
      await page.setViewportSize({ width, height: 900 });
      for (const path of ['/', '/speedcubing', '/eventos', '/socios', '/contacto', '/guia-padres', '/blog', '/acceder', '/hazte-socio']) {
        await page.goto(path);
        await settle(page);
        const overflow = await page.evaluate(() => ({
          scroll: document.documentElement.scrollWidth,
          client: document.documentElement.clientWidth,
        }));
        expect(overflow.scroll, `scrollWidth on ${path} at ${width}px`).toBeLessThanOrEqual(overflow.client);
      }
      const burger = page.locator('.nav__burger');
      if (width === 360) {
        await page.goto('/');
        await settle(page);
        await expect(burger).toBeVisible();
      } else if (width === 1280) {
        await page.goto('/');
        await settle(page);
        await expect(burger).toBeHidden();
      }
    });
  }
});
