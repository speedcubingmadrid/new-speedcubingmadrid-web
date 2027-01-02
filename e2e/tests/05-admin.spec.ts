import { createCompleteAccount, loginViaApi, type TestAccount } from '../helpers/accounts';
import { adminLogin } from '../helpers/admin';
import { birthDateForAge, uniqueEmail } from '../helpers/env';
import { expect, test } from '../helpers/fixtures';
import { alphaToken, capitalised } from '../helpers/names';

// Admin panel (D-038, D-040..D-042, D-053, D-054): dev admin login, people, file, reveal, history, manual
// membership, termination, export, roles and the "Admin" button of the public user bar.

const BIRTH = birthDateForAge(27);

test.describe('Admin panel (board)', () => {
  test.describe.configure({ mode: 'serial' });

  const token = capitalised(alphaToken(9));
  let person: TestAccount;
  const adminEmail = uniqueEmail('admin');

  test.beforeAll(async ({ browser }) => {
    // A person with accents in the name, created through the real registration endpoint.
    const context = await browser.newContext({ ignoreHTTPSErrors: true });
    try {
      person = await createCompleteAccount(context.request, {
        birthDate: BIRTH,
        firstName: 'José Ángel',
        lastName: `Núñez-${token}`,
      });
    } finally {
      await context.close();
    }
  });

  test('dev login lands on the panel with the dashboard cards @smoke', async ({ page }) => {
    await page.goto('/admin/');
    await expect(page.getByRole('link', { name: 'Entrar (desarrollo)' })).toBeVisible();
    await adminLogin(page, { email: adminEmail, name: 'Admin E2E', role: 'board' });
    await expect(page.getByRole('heading', { name: 'Inicio', level: 2 })).toBeVisible();
    for (const card of [
      'Socios activos',
      'Bajas programadas',
      'Pagos pendientes',
      'Altas (30 días)',
      'Bajas (30 días)',
      'Menores',
    ]) {
      await expect(page.getByText(card, { exact: true })).toBeVisible();
    }
    // Pendientes: one section each (the shared stack may hold items from other tests, so only the titles are checked).
    await expect(page.getByRole('heading', { name: 'Pendientes', level: 2 })).toBeVisible();
    for (const section of ['Peticiones de borrado', 'Conflictos de WCA ID', 'Posibles personas repetidas', 'Mayores de 18 sin acceso propio']) {
      await expect(page.getByRole('heading', { name: section, level: 3 })).toBeVisible();
    }
    const menu = page.getByRole('navigation', { name: 'Principal' });
    for (const item of ['Inicio', 'Personas', 'Socios', 'Documentos de socios', 'Exportar', 'Privacidad', 'Sistema']) {
      await expect(menu.getByRole('link', { name: item, exact: true })).toBeVisible();
    }
    await expect(page.getByText('Admin E2E').first()).toBeVisible();
  });

  test('people search ignores accents; the file reveals the birth date with a reason, which shows in Historial', async ({
    page,
  }) => {
    await adminLogin(page, { email: adminEmail, name: 'Admin E2E' });
    await page.getByRole('link', { name: 'Personas' }).click();
    await page.getByLabel('Buscar').fill(`jose angel nunez ${token.toLowerCase()}`);
    const link = page.getByRole('link', { name: `José Ángel Núñez-${token}` });
    await expect(link).toBeVisible();
    await expect(page.getByRole('cell', { name: person.email })).toBeVisible();
    await link.click();

    await expect(page.getByRole('heading', { name: `José Ángel Núñez-${token}`, level: 2 })).toBeVisible();
    await expect(page.getByText('Datos de la persona')).toBeVisible();
    await expect(page.getByText('Edad')).toBeVisible();

    // Masked until a reason is given.
    await expect(page.getByLabel('Valor oculto')).toBeVisible();
    await page.getByRole('button', { name: 'Mostrar' }).click();
    const dialog = page.getByRole('dialog', { name: 'Mostrar fecha de nacimiento' });
    await dialog.getByLabel('Motivo').fill('x');
    await dialog.getByRole('button', { name: 'Mostrar' }).click();
    await expect(dialog.getByText(/entre 3 y 200|al menos 3|3 caracteres/i).first()).toBeVisible();
    await dialog.getByLabel('Motivo').fill('Comprobación E2E');
    await dialog.getByRole('button', { name: 'Mostrar' }).click();
    await expect(dialog).toBeHidden();
    await expect(page.getByLabel('Valor oculto')).toHaveCount(0);
    await page.getByRole('button', { name: 'Ocultar' }).click();
    await expect(page.getByLabel('Valor oculto')).toBeVisible();

    await page.getByRole('tab', { name: 'Historial' }).click();
    const row = page.getByRole('row', { name: /Consulta de datos sensibles/ });
    await expect(row.first()).toBeVisible();
    await expect(row.first()).toContainText('Motivo: Comprobación E2E');
    await expect(row.first()).toContainText(adminEmail);
    // The value itself is never written to the history.
    await expect(page.getByRole('table')).not.toContainText(BIRTH);
  });

  test('manual membership for a non-member, then termination @smoke', async ({ page }) => {
    await adminLogin(page, { email: adminEmail, name: 'Admin E2E' });
    await page.getByRole('link', { name: 'Personas' }).click();
    await page.getByLabel('Buscar').fill(person.email);
    await page.getByRole('link', { name: `José Ángel Núñez-${token}` }).click();

    // No membership history yet: only the manual-grant form is offered.
    await expect(page.getByText('Esta persona no tiene historial de socio.')).toBeVisible();
    await page.getByRole('button', { name: 'Registrar alta' }).click();
    await expect(page.getByText('Alta manual registrada.')).toBeVisible();

    // Now a member: the membership card with its periods appears.
    await expect(page.getByRole('heading', { name: 'Membresía' })).toBeVisible();
    await expect(page.getByText('Estado', { exact: true }).first()).toBeVisible();
    await expect(page.getByText('Manual', { exact: true }).first()).toBeVisible(); // origin
    await page.getByRole('tab', { name: 'Periodos y pagos' }).click();
    await expect(page.getByRole('columnheader', { name: 'Inicio' })).toBeVisible();

    await page.getByRole('tab', { name: 'Acciones' }).click();
    await page.getByLabel('Cuándo').selectOption('immediate');
    await page.getByLabel('Motivo', { exact: true }).last().fill('Baja de prueba E2E');
    await page.getByRole('button', { name: 'Dar de baja' }).click();
    const confirm = page.getByRole('dialog', { name: 'Confirmar baja' });
    await expect(confirm).toBeVisible();
    await expect(confirm.getByText('La baja será inmediata')).toBeVisible();
    await confirm.getByRole('button', { name: 'Dar de baja' }).click();
    await expect(page.getByText('Baja registrada.')).toBeVisible();
  });

  test('export CSV downloads a file', async ({ page }) => {
    await adminLogin(page, { email: adminEmail, name: 'Admin E2E' });
    await page.getByRole('link', { name: 'Exportar' }).click();
    await expect(page.getByRole('heading', { name: 'Exportar socios' })).toBeVisible();
    await page.getByLabel('Formato').selectOption('csv');
    const download = page.waitForEvent('download');
    await page.getByRole('button', { name: 'Descargar' }).click();
    const file = await download;
    expect(file.suggestedFilename()).toMatch(/\.csv$/);
    await expect(page.getByText('Exportación descargada.')).toBeVisible();
    const stream = await file.createReadStream();
    const chunks: Buffer[] = [];
    for await (const chunk of stream) chunks.push(chunk as Buffer);
    const text = Buffer.concat(chunks).toString('utf8');
    expect(text.length).toBeGreaterThan(20);
    // "The file includes who generated it and when".
    expect(text).toContain(adminEmail);
  });

  test('VAT report shows the totals and downloads a CSV', async ({ page }) => {
    await adminLogin(page, { email: adminEmail, name: 'Admin E2E' });
    await page.getByRole('link', { name: 'Informe de IVA' }).click();
    await expect(page.getByRole('heading', { name: 'Informe de IVA', level: 2 })).toBeVisible();
    await page.getByLabel('Periodo').selectOption('');
    await expect(page.getByTestId('vat-totals').getByRole('cell', { name: 'Total', exact: true })).toBeVisible();
    await page.getByLabel('Formato').selectOption('csv');
    const download = page.waitForEvent('download');
    await page.getByRole('button', { name: 'Descargar' }).click();
    const file = await download;
    expect(file.suggestedFilename()).toMatch(/^informe-iva-\d{4}\.csv$/);
    await expect(page.getByText('Informe descargado.')).toBeVisible();
  });

  test('Liga AMS: the board creates a season and edits it while it has not started', async ({ page }) => {
    const code = `e2e-${Date.now().toString(36)}`;
    await adminLogin(page, { email: adminEmail, name: 'Admin E2E' });
    // "Liga" is a group in the menu: Gestionar (seasons) and Familiares.
    const nav = page.getByRole('navigation', { name: 'Principal' });
    await nav.getByRole('button', { name: 'Liga' }).click();
    await nav.getByRole('link', { name: 'Gestionar' }).click();
    await expect(page.getByRole('heading', { name: 'Liga AMS', level: 2 })).toBeVisible();
    await page.getByRole('button', { name: 'Nueva temporada' }).click();
    const dialog = page.getByRole('dialog', { name: 'Nueva temporada' });
    await dialog.getByLabel('Código (en la dirección web)').fill(code);
    await dialog.getByLabel('Nombre').fill(`Liga ${code}`);
    await dialog.getByLabel('Puntos máximos (X)').fill('12');
    await dialog.getByRole('button', { name: 'Crear temporada' }).click();
    await expect(dialog.getByText('Los puntos máximos (X) deben estar entre la mitad de N y N − 1.')).toBeVisible();
    await dialog.getByLabel('Puntos máximos (X)').fill('6');
    await dialog.getByRole('button', { name: 'Crear temporada' }).click();

    await expect(page.getByRole('heading', { name: `Liga ${code}`, level: 2 })).toBeVisible();
    await expect(page.getByText('En preparación')).toBeVisible();
    await expect(page.getByText('N = 10 · X = 6')).toBeVisible();
    await page.getByRole('button', { name: 'Editar' }).click();
    const edit = page.getByRole('dialog', { name: 'Editar temporada' });
    await edit.getByLabel('Puntos máximos (X)').fill('5');
    await edit.getByRole('button', { name: 'Guardar' }).click();
    await expect(page.getByText('N = 10 · X = 5')).toBeVisible();

    await page.getByRole('link', { name: '← Temporadas' }).click();
    await expect(page.getByTestId('league-seasons').getByRole('link', { name: `Liga ${code}` })).toBeVisible();

    // Familiares inbox (requests come from "Mi cuenta").
    await nav.getByRole('link', { name: 'Familiares' }).click();
    await expect(page).toHaveURL(/\/liga\/familiares$/);
    // Only one menu entry is the current page.
    await expect(nav.locator('[aria-current="page"]')).toHaveText('Familiares');
    await expect(page.getByRole('heading', { name: 'Familiares', level: 2 })).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Pendientes', level: 3 })).toBeVisible();

    // Members without a WCA ID (reminders and "¿Eres tú?" matches).
    await nav.getByRole('link', { name: 'Socios sin WCA' }).click();
    await expect(page.getByRole('heading', { name: 'Socios sin WCA', level: 2 })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Enviar recordatorio a todos' })).toBeVisible();

    // Galleries: without the Drive folder configured (dev stack) the page says so and cannot create one.
    await nav.getByRole('link', { name: 'Galerías' }).click();
    await expect(page.getByRole('heading', { name: 'Galerías', level: 2 })).toBeVisible();
    await expect(page.getByText('Falta configurar en el servidor la carpeta «Galerías» de Drive')).toBeVisible();
    await expect(page.getByRole('button', { name: 'Nueva galería' })).toBeDisabled();
  });

  test('"Salir" returns to the gate', async ({ page }) => {
    await adminLogin(page, { email: adminEmail, name: 'Admin E2E' });
    await page.getByRole('button', { name: 'Salir' }).click();
    await expect(page.getByRole('link', { name: 'Entrar (desarrollo)' })).toBeVisible();
    const me = await page.context().request.get('/api/admin/me');
    expect(me.status()).toBe(401);
  });
});

test.describe('Admin roles', () => {
  test('content_editor cannot see member screens and gets 403 from the member APIs @smoke', async ({ page }) => {
    await adminLogin(page, { email: uniqueEmail('editor'), name: 'Editora E2E', role: 'content_editor' });
    await expect(page.getByText('Tu rol no da acceso a datos de socios.')).toBeVisible();
    const menu = page.getByRole('navigation', { name: 'Principal' });
    await expect(menu.getByRole('link')).toHaveCount(2); // Inicio and Galerías (content, no member data)
    await expect(menu.getByRole('link', { name: 'Galerías' })).toBeVisible();
    await expect(menu.getByRole('link', { name: 'Personas' })).toHaveCount(0);
    await expect(page.getByText('Socios activos')).toHaveCount(0);
    await expect(page.getByRole('heading', { name: 'Pendientes' })).toHaveCount(0);

    // Typing the URLs does not help, and neither do direct API calls.
    await page.goto('/admin/personas');
    await expect(page.getByRole('heading', { name: 'Inicio', level: 2 })).toBeVisible();
    const request = page.context().request;
    for (const path of ['/api/admin/members', '/api/admin/people', '/api/admin/dashboard', '/api/admin/pendings', '/api/admin/reports/vat?year=2027']) {
      expect((await request.get(path)).status(), path).toBe(403);
    }
    expect((await request.get('/api/admin/me')).status()).toBe(200);
  });

  test('anonymous visitors get 401 from the admin API', async ({ request }) => {
    for (const path of ['/api/admin/members', '/api/admin/people', '/api/admin/dashboard']) {
      expect((await request.get(path)).status(), path).toBe(401);
    }
  });

  test('a board admin sign-in gives the matching member the padlock button to the panel (only board)', async ({
    page,
    browser,
  }) => {
    const request = page.context().request;
    const board = await createCompleteAccount(request, { birthDate: BIRTH });
    const editor = await createCompleteAccount(request, { birthDate: BIRTH });
    const plain = await createCompleteAccount(request, { birthDate: BIRTH });

    // Admin sign-ins with the same e-mail as the member accounts grant the roles (additive, presentational only).
    await adminLogin(page, { email: board.email, name: 'Junta E2E', role: 'board' });
    await page.getByRole('button', { name: 'Salir' }).click();
    await adminLogin(page, { email: editor.email, name: 'Editora E2E', role: 'content_editor' });
    await page.getByRole('button', { name: 'Salir' }).click();

    for (const [account, expectAdmin] of [
      [board, true],
      [editor, false],
      [plain, false],
    ] as [TestAccount, boolean][]) {
      const context = await browser.newContext({ ignoreHTTPSErrors: true });
      try {
        await loginViaApi(context.request, account.email);
        const member = await context.newPage();
        await member.goto('/');
        const bar = member.getByRole('group', { name: 'Usuario' });
        await expect(bar.getByRole('link', { name: 'Mi cuenta' })).toBeVisible();
        const admin = member.getByRole('banner').getByRole('link', { name: 'Panel de administración' });
        if (expectAdmin) {
          await expect(admin).toBeVisible();
          await expect(admin).toHaveAttribute('href', '/admin/');
        } else {
          await expect(admin).toHaveCount(0);
        }
      } finally {
        await context.close();
      }
    }
  });
});
