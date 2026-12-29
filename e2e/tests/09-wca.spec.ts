import type { Page } from '@playwright/test';
import { createCompleteAccount, loginViaUi } from '../helpers/accounts';
import { birthDateForAge, RUN_ID, uniqueEmail } from '../helpers/env';
import { expect, test } from '../helpers/fixtures';
import { clickNext, fillDataStep, grantConsents } from '../helpers/forms';
import { linkIn, waitForMail } from '../helpers/mailpit';

// WCA account (docs/functional/accounts.md "Cuenta de la WCA") through the local WCA simulator (Wca__OAuth__Simulator).

/** A WCA user number and WCA ID unique to this run (the simulator accepts any). */
function wcaPerson(n: number): { userId: string; wcaId: string } {
  const seed = (parseInt(RUN_ID, 36) % 900_000) * 10 + n;
  const letters = Array.from({ length: 4 }, (_, i) => String.fromCharCode(65 + ((seed >> (i * 3)) % 26))).join('');
  return { userId: String(100_000 + seed), wcaId: `2026${letters}${String(seed % 100).padStart(2, '0')}` };
}

/** The simulator's consent page: fill the WCA person and authorise. */
async function authorizeOnSimulator(page: Page, person: { userId: string; wcaId: string; name: string }): Promise<void> {
  await expect(page.getByText('Simulador — no es la WCA.')).toBeVisible();
  await page.getByLabel('Número de usuario de la WCA').fill(person.userId);
  await page.getByLabel('WCA ID').fill(person.wcaId);
  await page.getByLabel('Nombre').fill(person.name);
  await page.getByRole('button', { name: 'Autorizar' }).click();
}

test.describe('WCA account', () => {
  test('sign up with the WCA, confirm the e-mail, then enter with the WCA', async ({ page }) => {
    const person = { ...wcaPerson(1), name: 'Lucía Prueba Wca' };
    const email = uniqueEmail('wca');

    await page.goto('/acceder');
    await page.getByRole('link', { name: 'Entrar con la WCA' }).click();
    await authorizeOnSimulator(page, person);

    // No account yet: the registration wizard in WCA mode (no password, no ALTCHA), name prefilled.
    await expect(page).toHaveURL(/\/registro\?wca=1/);
    await expect(page.getByText(`Has entrado con la WCA (WCA ID ${person.wcaId})`)).toBeVisible();
    await expect(page.getByLabel('Nombre', { exact: true })).toHaveValue('Lucía');
    await expect(page.getByLabel('Apellidos')).toHaveValue('Prueba Wca');
    await expect(page.getByLabel('Contraseña')).toHaveCount(0);
    await page.getByLabel('Correo electrónico').fill(email);
    await clickNext(page);
    await fillDataStep(page, birthDateForAge(30));
    await clickNext(page);
    await grantConsents(page);
    await page.getByRole('button', { name: 'Crear cuenta' }).click();
    await expect(page.getByText('Revisa tu correo.')).toBeVisible();

    const mail = await waitForMail(email, 'Confirma tu correo');
    await page.goto(linkIn(mail, /confirmar-correo/));
    await expect(page.getByText('Correo confirmado.')).toBeVisible();

    await page.goto('/acceder?returnUrl=%2Fcuenta%3Ftab%3Dacceso');
    // The header has just cached "anonymous" for this tab: it must not survive the WCA round trip.
    const bar = page.getByRole('group', { name: 'Usuario' });
    await expect(bar.getByRole('link', { name: 'Acceder' })).toBeVisible();
    await page.getByRole('link', { name: 'Entrar con la WCA' }).click();
    await authorizeOnSimulator(page, person);
    await expect(page).toHaveURL(/\/cuenta\?tab=acceso/);
    await expect(page.getByText('Tu cuenta está vinculada a la WCA')).toBeVisible();
    await expect(page.getByText(person.wcaId)).toBeVisible();
    await expect(bar.getByRole('link', { name: 'Mi cuenta' })).toBeVisible();
    await expect(bar.getByRole('link', { name: 'Acceder' })).toHaveCount(0);
    // No password here: the e-mail/password forms are not offered.
    await expect(page.getByRole('heading', { name: 'Cambiar la contraseña' })).toHaveCount(0);
  });

  test('a password account links the WCA from Mi cuenta and loses its password', async ({ page }) => {
    const account = await createCompleteAccount(page.context().request, { birthDate: birthDateForAge(30) });
    const person = { ...wcaPerson(2), name: 'Completa Automática' };
    await loginViaUi(page, account);
    await page.goto('/cuenta');

    // Fixed notice for accounts without WCA ID.
    await page.getByRole('button', { name: 'Vincular mi cuenta de la WCA' }).click();
    await page.locator('#wca-link-password').fill(account.password);
    await page.getByRole('button', { name: 'Ir a la WCA para vincular' }).click();
    await authorizeOnSimulator(page, person);

    await expect(page).toHaveURL(/\/cuenta\?tab=acceso&wca=linked/);
    await expect(page.getByText('Has vinculado tu cuenta de la WCA.')).toBeVisible();
    await waitForMail(account.email, 'Has vinculado tu cuenta de la WCA');

    // The password no longer works; the message points to the WCA button.
    await page.context().clearCookies();
    await page.goto('/acceder');
    await page.getByLabel('Correo electrónico').fill(account.email);
    await page.getByLabel('Contraseña', { exact: true }).fill(account.password);
    await page.getByRole('button', { name: 'Entrar' }).click();
    await expect(page.getByRole('alert')).toContainText('entra con «Entrar con la WCA»');
  });

  test('a WCA ID typed in the login field goes to the WCA', async ({ page }) => {
    await page.goto('/acceder');
    await page.getByLabel('Correo electrónico').fill(wcaPerson(3).wcaId);
    await page.getByRole('button', { name: 'Entrar' }).click();
    await expect(page.getByText('Simulador — no es la WCA.')).toBeVisible();
  });
});
