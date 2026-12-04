import type { Page } from '@playwright/test';
import { createConfirmedAccount, loginViaApi, type TestAccount } from '../helpers/accounts';
import { expect, test } from '../helpers/fixtures';
import { linkIn, waitForMailContaining } from '../helpers/mailpit';
import { totp } from '../helpers/totp';

// Security UX (D-055): optional TOTP two-step verification and the "close all sessions" link of the alert mails.

async function submitLoginForm(page: Page, account: TestAccount): Promise<void> {
  await page.goto('/acceder');
  await page.getByLabel('Correo electrónico').fill(account.email);
  await page.getByLabel('Contraseña', { exact: true }).fill(account.password);
  await page.getByRole('button', { name: 'Entrar' }).click();
}

test.describe('Two-step verification', () => {
  test.describe.configure({ mode: 'serial' });
  let account: TestAccount;
  let secret = '';
  let recoveryCodes: string[] = [];

  test('enable 2FA in Mi cuenta > Acceso with the shown secret @smoke', async ({ page }) => {
    const request = page.context().request;
    account = await createConfirmedAccount(request, { firstName: 'Doble', lastName: 'Factor' });
    await loginViaApi(request, account.email);

    await page.goto('/cuenta#acceso');
    await expect(page.getByRole('heading', { name: 'Verificación en dos pasos' })).toBeVisible();
    await page.getByRole('button', { name: 'Activar la verificación en dos pasos' }).click();

    // The password is asked again before a secret is created.
    await page.locator('#tf-start-pass').fill('una-contraseña-equivocada');
    await page.getByRole('button', { name: 'Continuar' }).click();
    await expect(page.getByRole('alert')).toContainText('contraseña no es correcta');
    await page.locator('#tf-start-pass').fill(account.password);
    await page.getByRole('button', { name: 'Continuar' }).click();

    // QR of the otpauth:// URI, drawn as inline SVG (no data: URL, so no CSP exception).
    const qr = page.getByRole('img', { name: /código QR/i });
    await expect(qr).toBeVisible();
    expect((await qr.locator('path').getAttribute('d'))?.length ?? 0).toBeGreaterThan(500);

    secret = ((await page.locator('code.totp-secret').textContent()) ?? '').replace(/\s/g, '');
    expect(secret).toMatch(/^[A-Z2-7]{16,}$/);
    await expect(page.getByRole('link', { name: 'Abrir en la aplicación de autenticación' })).toHaveAttribute(
      'href',
      /^otpauth:\/\/totp\//,
    );

    // A wrong code does not enable it; the right one (computed here, RFC 6238) does.
    await page.locator('#tf-confirm-code').fill('000000');
    await page.getByRole('button', { name: 'Activar', exact: true }).click();
    await expect(page.getByRole('alert')).toContainText('El código no es correcto');
    await page.locator('#tf-confirm-code').fill(totp(secret));
    await page.getByRole('button', { name: 'Activar', exact: true }).click();

    await expect(page.getByRole('heading', { name: 'Tus códigos de recuperación' })).toBeVisible();
    recoveryCodes = (await page.locator('.recovery-codes code').allTextContents()).map((c) => c.trim());
    expect(recoveryCodes).toHaveLength(10);
    await page.getByRole('button', { name: 'Ya los he guardado' }).click();
    await expect(page.getByText('Verificación en dos pasos activada.').first()).toBeVisible();
    await expect(page.getByText('Te quedan 10 códigos de recuperación sin usar.')).toBeVisible();
  });

  test('login now asks for the code: wrong code refused, app code accepted @smoke', async ({ page }) => {
    await submitLoginForm(page, account);
    await expect(page.getByRole('heading', { name: 'Verificación en dos pasos' })).toBeVisible();

    await page.getByLabel('Código').fill('123456');
    await page.getByRole('button', { name: 'Continuar' }).click();
    await expect(page.getByRole('alert')).toContainText('El código no es correcto');

    // The code of the step used at activation may be refused as a replay: take the first accepted one of the
    // neighbouring steps (the server tolerates clock skew of one step).
    let loggedIn = false;
    for (const offset of [0, 1, -1]) {
      await page.getByLabel('Código').fill(totp(secret, Date.now(), offset));
      await page.getByRole('button', { name: 'Continuar' }).click();
      try {
        await expect(page).toHaveURL(/\/cuenta/, { timeout: 5_000 });
        loggedIn = true;
        break;
      } catch {
        /* try the next step */
      }
    }
    expect(loggedIn, 'a TOTP code of the current or a neighbouring step is accepted').toBe(true);
    // (An account without a complete profile lands on /cuenta/completar.)
    await page.goto('/cuenta');
    await expect(page.getByText('Hola,')).toBeVisible();
  });

  test('a recovery code works once', async ({ page }) => {
    const code = recoveryCodes[0]!;
    await submitLoginForm(page, account);
    await page.getByLabel('Código').fill(code);
    await page.getByRole('button', { name: 'Continuar' }).click();
    await expect(page).toHaveURL(/\/cuenta/);

    await page.goto('/cuenta#acceso');
    await expect(page.getByText('Te quedan 9 códigos de recuperación sin usar.')).toBeVisible();
    await page.getByRole('button', { name: 'Cerrar sesión en este dispositivo' }).click();
    await expect(page).toHaveURL(/\/acceder/);

    // Same recovery code again: refused.
    await submitLoginForm(page, account);
    await page.getByLabel('Código').fill(code);
    await page.getByRole('button', { name: 'Continuar' }).click();
    await expect(page.getByRole('alert')).toContainText('El código no es correcto');
    await expect(page).toHaveURL(/\/acceder/);

    // A different one still works.
    await page.getByLabel('Código').fill(recoveryCodes[1]!);
    await page.getByRole('button', { name: 'Continuar' }).click();
    await expect(page).toHaveURL(/\/cuenta/);
  });
});

test.describe('Close all sessions', () => {
  test('the link of the new-device mail closes every session, only after confirming', async ({ browser }) => {
    const first = await browser.newContext({ ignoreHTTPSErrors: true });
    const second = await browser.newContext({ ignoreHTTPSErrors: true });
    const mailContext = await browser.newContext({ ignoreHTTPSErrors: true });
    try {
      const account = await createConfirmedAccount(first.request, { firstName: 'Sesiones', lastName: 'Abiertas' });
      // First device: no alert. Second device (a new browser context has no device cookie): alert mail.
      await loginViaApi(first.request, account.email);
      await loginViaApi(second.request, account.email);
      expect((await first.request.get('/api/me')).status()).toBe(200);
      expect((await second.request.get('/api/me')).status()).toBe(200);

      const mail = await waitForMailContaining(account.email, '/cerrar-sesiones?token=');
      const link = linkIn(mail, /cerrar-sesiones\?token=/);

      // Opening the link (mail scanners do) changes nothing.
      const page = await mailContext.newPage();
      await page.goto(link);
      await expect(page.getByRole('button', { name: 'Cerrar todas las sesiones' })).toBeVisible();
      expect((await first.request.get('/api/me')).status()).toBe(200);

      await page.getByRole('button', { name: 'Cerrar todas las sesiones' }).click();
      await expect(page.getByText('Hemos cerrado todas las sesiones de tu cuenta.')).toBeVisible();
      expect((await first.request.get('/api/me')).status()).toBe(401);
      expect((await second.request.get('/api/me')).status()).toBe(401);

      // The token is single use.
      await page.goto(link);
      await page.getByRole('button', { name: 'Cerrar todas las sesiones' }).click();
      await expect(page.getByRole('alert')).toContainText('El enlace no es válido o ha caducado');
    } finally {
      await first.close();
      await second.close();
      await mailContext.close();
    }
  });

  test('changing the password sends the alert with the same link and ends the other sessions', async ({ browser }) => {
    const first = await browser.newContext({ ignoreHTTPSErrors: true });
    const other = await browser.newContext({ ignoreHTTPSErrors: true });
    try {
      const account = await createConfirmedAccount(first.request, { firstName: 'Cambia', lastName: 'Clave' });
      await loginViaApi(first.request, account.email);
      await loginViaApi(other.request, account.email);

      const page = await first.newPage();
      await page.goto('/cuenta#acceso');
      await page.locator('#chg-pass-current').fill(account.password);
      await page.locator('#chg-pass-new').fill('Otra-Frase-Larga-Y-Distinta-5120');
      await page.locator('#chg-pass-confirm').fill('Otra-Frase-Larga-Y-Distinta-5120');
      await page.getByRole('button', { name: 'Cambiar contraseña' }).click();
      await expect(page.getByText('Contraseña cambiada. Hemos cerrado la sesión en tus otros dispositivos.')).toBeVisible();

      expect((await other.request.get('/api/me')).status()).toBe(401);
      expect((await first.request.get('/api/me')).status()).toBe(200);
      const mail = await waitForMailContaining(account.email, 'La contraseña de tu cuenta se ha cambiado');
      expect(linkIn(mail, /cerrar-sesiones\?token=/)).toContain('/cerrar-sesiones?token=');
    } finally {
      await first.close();
      await other.close();
    }
  });
});
