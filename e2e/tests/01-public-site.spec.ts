import { expect, test } from '../helpers/fixtures';

// Public site (docs/functional/public-site.md, D-049/D-050/D-052). The auto `consoleGuard` fixture fails every test
// of this file on Content Security Policy violations.

const TOAST = 'Esta página aún no está disponible';

test.describe('Public site', () => {
  test('home renders with the main menu in the D-049 order @smoke', async ({ page }) => {
    await page.goto('/');
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();

    const nav = page.getByRole('navigation', { name: 'Principal' });
    const top = nav.locator('ul.nav__list > li');
    // Wait for the header island to hydrate and resolve the visitor (anonymous) before reading the menu.
    await expect(page.getByRole('group', { name: 'Usuario' }).getByRole('link', { name: 'Acceder' })).toBeVisible();

    const structure = await top.evaluateAll((items) =>
      items.map((li) => ({
        label: li.querySelector(':scope > a')?.textContent?.trim() ?? '',
        children: Array.from(li.querySelectorAll(':scope > ul > li > a')).map((a) => a.textContent?.trim() ?? ''),
      })),
    );
    expect(structure).toEqual([
      { label: 'Inicio', children: [] },
      { label: 'Speedcubing', children: [] },
      { label: 'Liga AMS', children: ['Liga Familiares'] },
      { label: 'Eventos', children: [] },
      { label: 'Contacto', children: ['Colaboración'] },
      { label: 'Blog', children: [] },
      { label: 'Documentos', children: [] },
    ]);
    // The gallery is members-only.
    await expect(nav.getByRole('link', { name: 'Galería' })).toHaveCount(0);
  });

  test('anonymous user bar offers Acceder / Registro and Hazte socio @smoke', async ({ page }) => {
    await page.goto('/');
    const bar = page.getByRole('group', { name: 'Usuario' });
    await expect(bar.getByRole('link', { name: 'Acceder' })).toHaveAttribute('href', '/acceder');
    await expect(bar.getByRole('link', { name: 'Registro' })).toHaveAttribute('href', '/registro');
    await expect(bar.getByRole('link', { name: 'Hazte socio' })).toHaveAttribute('href', '/hazte-socio');
    await expect(bar.getByRole('link', { name: 'Mi cuenta' })).toHaveCount(0);
    await expect(bar.getByRole('button', { name: 'Área socios' })).toHaveCount(0);
    await expect(page.getByRole('link', { name: 'Panel de administración' })).toHaveCount(0);
  });

  test('pages that do not exist yet show the "no disponible" toast @smoke', async ({ page }) => {
    await page.goto('/');
    const nav = page.getByRole('navigation', { name: 'Principal' });
    const toast = page.locator('#toast-region').getByText(TOAST);

    await nav.getByRole('button', { name: 'Submenú de Contacto' }).click();
    await nav.getByRole('link', { name: 'Colaboración' }).click();
    await expect(toast).toBeVisible();
    await expect(page).toHaveURL(/\/$/);

    await page.getByRole('contentinfo').getByRole('link', { name: 'Dona' }).click();
    await expect(toast).toBeVisible();
    await expect(page).toHaveURL(/\/$/);
  });

  test('Liga AMS and Liga Familiares open from the menu ', async ({ page }) => {
    await page.goto('/');
    const nav = page.getByRole('navigation', { name: 'Principal' });
    await nav.getByRole('link', { name: 'Liga AMS', exact: true }).click();
    await expect(page).toHaveURL(/\/liga$/);
    await expect(page.getByRole('heading', { name: 'Liga AMS', level: 1 })).toBeVisible();
    await expect(page.getByRole('link', { name: 'Reglamento de la Liga' })).toHaveAttribute('href', '/docs/reglamento-liga-ams.pdf');
    await expect(page.getByRole('complementary', { name: 'Patrocinio' }).getByRole('link', { name: 'GAN cube' })).toHaveAttribute('href', 'https://www.gancube.com/');

    await nav.getByRole('button', { name: 'Submenú de Liga AMS' }).click();
    await nav.getByRole('link', { name: 'Liga Familiares' }).click();
    await expect(page).toHaveURL(/\/liga\/familiares$/);
    await expect(page.getByRole('heading', { name: 'Liga Familiares', level: 1 })).toBeVisible();

    const missing = await page.goto('/liga?temporada=no-existe');
    expect(missing?.status()).toBe(404);
  });

  test('static pages render', async ({ page }) => {
    for (const [path, heading] of [
      ['/speedcubing', /qué es el speedcubing/i],
      ['/eventos', /eventos/i],
      ['/contacto', /contacto/i],
      ['/documentos', /documentos de la asociación/i],
    ] as const) {
      const response = await page.goto(path);
      expect(response?.status(), path).toBe(200);
      // /speedcubing and /documentos have no <h1> today (see e2e-tests.md, known findings): any heading will do.
      await expect(page.getByRole('heading', { name: heading }).first(), path).toBeVisible();
    }
  });

  test('blog lists posts and a post opens', async ({ page }) => {
    await page.goto('/blog');
    await expect(page.getByRole('heading', { level: 1 })).toContainText(/blog/i);
    const firstPost = page.locator('main a[href^="/blog/"]:not([href^="/blog/categoria"]):not([href="/blog/rss.xml"])').first();
    await expect(firstPost).toBeVisible();
    const href = await firstPost.getAttribute('href');
    await firstPost.click();
    await expect(page).toHaveURL(new RegExp(`${href}$`));
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
  });

  test('parents guide deep link opens the question', async ({ page }) => {
    await page.goto('/guia-padres');
    const link = page.locator('a[data-guide-link]').first();
    const href = (await link.getAttribute('href'))!;
    const question = (await link.textContent())!.trim();
    await page.goto(`/guia-padres${href}`);
    const details = page.locator(`details${href}`);
    await expect(details).toHaveAttribute('open', '');
    await expect(details.getByRole('heading', { name: question })).toBeVisible();
  });

  test('public members list renders', async ({ page }) => {
    const response = await page.goto('/socios');
    expect(response?.status()).toBe(200);
    await expect(page.getByRole('heading', { level: 1, name: 'Socios' })).toBeVisible();
    await expect(page.getByLabel('Buscar por nombre')).toBeVisible();
  });

  test('unknown page shows the 404 page', async ({ page }) => {
    const response = await page.goto('/esta-pagina-no-existe');
    expect(response?.status()).toBe(404);
    await expect(page.getByRole('heading', { name: 'Página no encontrada' })).toBeVisible();
    await page.getByRole('link', { name: 'Volver al inicio' }).click();
    await expect(page).toHaveURL(/\/$/);
  });

  test('/admin is not indexed and gates anonymous visitors', async ({ page }) => {
    const response = await page.goto('/admin/');
    expect(response?.headers()['x-robots-tag']).toContain('noindex');
    await expect(page.getByRole('link', { name: 'Entrar (desarrollo)' })).toBeVisible();
  });
});

test.describe('Cookie notice', () => {
  // A first visit: nothing in localStorage (the config closes the notice for every other test).
  test.use({ storageState: { cookies: [], origins: [] } });

  test('informs once and stays closed after "Entendido"', async ({ page }) => {
    await page.goto('/');
    const notice = page.getByRole('region', { name: 'Aviso de cookies' });
    await expect(notice).toBeVisible();
    await expect(notice.getByRole('link', { name: 'Más información' })).toHaveAttribute('href', '/legal/cookies');

    await notice.getByRole('button', { name: 'Entendido' }).click();
    await expect(notice).toBeHidden();

    await page.goto('/speedcubing');
    await expect(page.getByRole('region', { name: 'Aviso de cookies' })).toBeHidden();
  });
});
