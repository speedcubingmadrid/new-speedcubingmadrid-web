import { solveAltcha } from '../helpers/altcha';
import { createConfirmedAccount, loginViaApi, loginViaUi, type TestAccount } from '../helpers/accounts';
import { PASSWORD, birthDateForAge, uniqueEmail } from '../helpers/env';
import { expect, test } from '../helpers/fixtures';
import { clickNext, fillAccountStep, fillDataStep, grantConsents, validNif, waitForAltcha } from '../helpers/forms';
import { countMails, linkIn, waitForMail } from '../helpers/mailpit';

// Register -> confirm -> login -> complete profile -> consents (docs/functional/accounts.md).

test.describe('Register and login', () => {
  test.describe.configure({ mode: 'serial' });
  const account: TestAccount = {
    email: uniqueEmail('reg'),
    password: PASSWORD,
    firstName: 'Registro',
    lastName: 'Completo',
  };

  test('register in three steps, confirm by e-mail, then log in @smoke', async ({ page }) => {
    await page.goto('/registro');
    await expect(page.getByRole('heading', { name: 'Paso 1 de 3: Cuenta' })).toBeVisible();
    await fillAccountStep(page, account);
    await clickNext(page);

    await expect(page.getByRole('heading', { name: 'Paso 2 de 3: Datos' })).toBeVisible();
    await fillDataStep(page, birthDateForAge(30));
    await clickNext(page);

    await expect(page.getByRole('heading', { name: 'Paso 3 de 3: Consentimientos' })).toBeVisible();
    await grantConsents(page);
    await waitForAltcha(page);
    await page.getByRole('button', { name: 'Crear cuenta' }).click();
    await expect(page.getByText('Revisa tu correo.')).toBeVisible();

    // The confirmation link comes through Mailpit.
    const mail = await waitForMail(account.email, 'Confirma tu correo');
    await page.goto(linkIn(mail, /confirmar-correo/));
    await expect(page.getByText('Correo confirmado.')).toBeVisible();

    await loginViaUi(page, account);
    // Birth date and consents were collected at registration: the profile is complete.
    await expect(page).toHaveURL(/\/cuenta$/);
    await expect(page.getByText(`Hola, ${account.firstName}`)).toBeVisible();
    await expect(page.getByText('Completa tu perfil')).toHaveCount(0);
    // The user bar now shows the account, not the guest links.
    const bar = page.getByRole('group', { name: 'Usuario' });
    await expect(bar.getByRole('link', { name: 'Mi cuenta' })).toBeVisible();
    await expect(bar.getByRole('link', { name: 'Acceder' })).toHaveCount(0);
    await expect(bar.getByRole('link', { name: 'Hazte socio' })).toBeVisible();
  });

  test('registering an existing e-mail looks the same (no enumeration)', async ({ page }) => {
    await page.goto('/registro');
    await fillAccountStep(page, { ...account, firstName: 'Otra', lastName: 'Persona' });
    await clickNext(page);
    await fillDataStep(page, birthDateForAge(25));
    await clickNext(page);
    await grantConsents(page);
    await waitForAltcha(page);
    await page.getByRole('button', { name: 'Crear cuenta' }).click();
    // Same generic confirmation as for a brand-new address.
    await expect(page.getByText('Revisa tu correo.')).toBeVisible();
    await expect(page.getByText('Te hemos enviado un correo para confirmar tu dirección.')).toBeVisible();
    // The existing owner is told, by mail, instead.
    await waitForMail(account.email, 'Ya tienes una cuenta en AMS');
  });

  test('wrong password shows the generic message, the right one gets in; logout works', async ({ page }) => {
    await page.goto('/acceder');
    await page.getByLabel('Correo electrónico').fill(account.email);
    await page.getByLabel('Contraseña', { exact: true }).fill('Contraseña-Incorrecta-123');
    await page.getByRole('button', { name: 'Entrar' }).click();
    await expect(page.getByRole('alert')).toContainText('Correo o contraseña incorrectos.');
    await expect(page).toHaveURL(/\/acceder/);

    // An unknown e-mail gets exactly the same message.
    await page.getByLabel('Correo electrónico').fill(uniqueEmail('nobody'));
    await page.getByRole('button', { name: 'Entrar' }).click();
    await expect(page.getByRole('alert')).toContainText('Correo o contraseña incorrectos.');

    await loginViaUi(page, account);
    await page.goto('/cuenta#acceso');
    await page.getByRole('button', { name: 'Cerrar sesión en este dispositivo' }).click();
    await expect(page).toHaveURL(/\/acceder/);
    await page.goto('/cuenta');
    await expect(page).toHaveURL(/\/acceder\?returnUrl=/);
  });
});

test.describe('Incomplete profile', () => {
  test('alert in /cuenta, complete the profile, then the consents', async ({ page }) => {
    // API-seeded account with only name + e-mail + password: the profile is incomplete.
    const request = page.context().request;
    const account = await createConfirmedAccount(request);
    await loginViaApi(request, account.email);

    await page.goto('/cuenta');
    const alert = page.getByRole('status').filter({ hasText: 'Completa tu perfil' });
    await expect(alert).toBeVisible();
    await expect(alert.getByText('Datos personales')).toBeVisible();
    await expect(alert.getByText('Consentimientos')).toBeVisible();
    await alert.getByRole('link', { name: 'Completar perfil' }).click();
    await expect(page).toHaveURL(/\/cuenta\/completar/);

    // Step 1: personal data (the birth date can be set once).
    await expect(page.getByRole('heading', { name: 'Datos personales' })).toBeVisible();
    await page.getByLabel('Fecha de nacimiento').fill(birthDateForAge(28));
    await page.getByLabel('NIF / NIE', { exact: true }).fill(validNif()); // mandatory from 18
    await page.getByRole('button', { name: 'Guardar', exact: true }).click();

    // Step 2: the mandatory consent.
    const dataConsent = page.getByRole('group', { name: /Tratamiento de datos/ });
    await expect(dataConsent).toBeVisible();
    await dataConsent.getByLabel('Acepto').check();
    await page.getByRole('button', { name: 'Guardar consentimientos' }).click();

    await expect(page.getByText('Tu perfil está completo.')).toBeVisible();
    await page.getByRole('link', { name: 'Ir a mi cuenta' }).click();
    await expect(page.getByText('Hola,')).toBeVisible();
    await expect(page.getByText('Completa tu perfil')).toHaveCount(0);

    await page.getByRole('tab', { name: 'Consentimientos' }).click();
    await expect(page.getByRole('group', { name: /Tratamiento de datos/ }).getByLabel('Acepto')).toBeChecked();
  });

  test('the confirmation link works only once', async ({ page }) => {
    const request = page.context().request;
    const email = uniqueEmail('once');
    const res = await request.post('/api/auth/register', {
      data: { firstName: 'Una', lastName: 'Vez', email, password: PASSWORD, altcha: await solveAltcha(request) },
    });
    expect(res.status()).toBe(202);
    const mail = await waitForMail(email, 'Confirma tu correo');
    const link = linkIn(mail, /confirmar-correo/);
    await page.goto(link);
    await expect(page.getByText('Correo confirmado.')).toBeVisible();
    await page.goto(link);
    await expect(page.getByRole('alert')).toContainText('El enlace no es válido o ha caducado');
    expect(await countMails(email, 'Confirma tu correo')).toBe(1);
  });
});
