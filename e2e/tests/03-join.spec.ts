import { createCompleteAccount, createConfirmedAccount, loginViaApi, type TestAccount } from '../helpers/accounts';
import { PASSWORD, birthDateForAge, uniqueEmail } from '../helpers/env';
import { expect, test } from '../helpers/fixtures';
import {
  clickNext,
  fillAccountStep,
  fillDataStep,
  grantConsents,
  validNif,
  waitForAltcha,
} from '../helpers/forms';
import { expectThankYou, submitPayment } from '../helpers/join';
import { countMails, waitForMail } from '../helpers/mailpit';
import { cancelInSimulator, declineInSimulator, payInSimulator } from '../helpers/simulator';

// Join flow `/hazte-socio` against the Stripe simulator (D-032, D-034; docs/functional/membership.md).
// Anonymous joins are limited to 5 per hour per IP, so only two anonymous submissions are made per run
// (new adult, existing account); the minors and the resume case use signed-in accounts (limited per account).

const WELCOME = 'Ya eres socio de la AMS';

test.describe('Join (anonymous)', () => {
  test('new adult: declined card, then paid, becomes a member @smoke', async ({ page }) => {
    const account: TestAccount = {
      email: uniqueEmail('join'),
      password: PASSWORD,
      firstName: 'Alta',
      lastName: 'Anónima',
    };
    await page.goto('/hazte-socio');
    await expect(page.getByRole('heading', { name: 'Paso 1 de 4: Cuenta' })).toBeVisible();
    await fillAccountStep(page, account);
    await clickNext(page);
    await expect(page.getByRole('heading', { name: 'Paso 2 de 4: Datos' })).toBeVisible();
    await fillDataStep(page, birthDateForAge(31));
    await clickNext(page);
    await expect(page.getByRole('heading', { name: 'Paso 3 de 4: Consentimientos' })).toBeVisible();
    await grantConsents(page, ['newsletter']);
    await clickNext(page);
    await expect(page.getByRole('heading', { name: 'Paso 4 de 4: Resumen y pago' })).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Cuota de socio' })).toBeVisible();
    await waitForAltcha(page);
    await submitPayment(page, { anonymous: true });

    await declineInSimulator(page);
    await payInSimulator(page);
    await expectThankYou(page);

    // The anonymous join also signed the new member in: the user bar and the menu show the member view.
    const bar = page.getByRole('group', { name: 'Usuario' });
    await expect(bar.getByRole('button', { name: 'Área socios' })).toBeVisible();
    await expect(bar.getByRole('link', { name: 'Mi cuenta' })).toBeVisible();
    await expect(bar.getByRole('link', { name: 'Hazte socio' })).toHaveCount(0);
    await expect(page.getByRole('navigation', { name: 'Principal' }).getByRole('link', { name: 'Galería' })).toBeVisible();
    await bar.getByRole('button', { name: 'Área socios' }).click();
    await expect(bar.getByRole('link', { name: 'Documentos de socios' })).toBeVisible();
    await expect(bar.getByRole('link', { name: 'Listado de socios' })).toBeVisible();
    await expect(bar.getByRole('link', { name: 'Cancelar suscripción' })).toBeVisible();

    // Both the confirmation and the welcome mail arrive, the welcome one exactly once.
    await waitForMail(account.email, 'Confirma tu correo');
    await waitForMail(account.email, WELCOME);
    expect(await countMails(account.email, WELCOME)).toBe(1);

    // The member screen of the account.
    await page.goto('/cuenta?tab=socio');
    await expect(page.getByText('Estado:')).toContainText('Socio');
    await expect(page.getByRole('cell', { name: 'Pagado' })).toBeVisible();
  });

  test('an existing account e-mail is told to log in', async ({ page }) => {
    const existing = await createConfirmedAccount(page.context().request);
    await page.goto('/hazte-socio');
    await fillAccountStep(page, { ...existing, firstName: 'Otra', lastName: 'Vez' });
    await clickNext(page);
    await fillDataStep(page, birthDateForAge(40));
    await clickNext(page);
    await grantConsents(page);
    await clickNext(page);
    await waitForAltcha(page);
    const joinCall = page.waitForResponse((r) => r.url().endsWith('/api/membership/join'));
    await page.getByRole('button', { name: 'Pagar con tarjeta' }).click();
    const response = await joinCall;
    test.skip(response.status() === 429, 'Anonymous join rate limit (5 per hour per IP) exhausted.');
    expect(response.status()).toBe(409);
    await expect(page.getByText('Ya tienes cuenta con ese correo: inicia sesión para hacerte socio.')).toBeVisible();
    await expect(page.getByRole('link', { name: 'Iniciar sesión' }).first()).toHaveAttribute(
      'href',
      /\/acceder\?returnUrl=%2Fhazte-socio/,
    );
    // No checkout was opened.
    await expect(page).toHaveURL(/\/hazte-socio$/);
  });

  test('the guardian block appears for minors and not for adults (no submission)', async ({ page }) => {
    await page.goto('/hazte-socio');
    await fillAccountStep(page, {
      email: uniqueEmail('ui'),
      password: PASSWORD,
      firstName: 'Solo',
      lastName: 'Interfaz',
    });
    await clickNext(page);
    await page.getByLabel('Fecha de nacimiento').fill(birthDateForAge(16));
    await expect(page.getByRole('group', { name: 'Datos del tutor o tutora' })).toBeVisible();
    await expect(page.getByText('Al ser menor de 18 años necesitamos los datos de tu tutor o tutora.')).toBeVisible();
    await page.getByLabel('Fecha de nacimiento').fill(birthDateForAge(13));
    await expect(page.getByText('Al ser menor de 14 años, tu tutor o tutora debe rellenar este registro contigo')).toBeVisible();
    await page.getByLabel('Fecha de nacimiento').fill(birthDateForAge(22));
    await expect(page.getByRole('group', { name: 'Datos del tutor o tutora' })).toHaveCount(0);
    // A future date is refused client-side.
    await page.getByLabel('Fecha de nacimiento').fill(birthDateForAge(-1));
    await clickNext(page);
    await expect(page.getByText('La fecha de nacimiento no puede ser futura.')).toBeVisible();
  });
});

test.describe('Join (signed in, minors)', () => {
  async function incompleteAccount(page: import('@playwright/test').Page): Promise<TestAccount> {
    const request = page.context().request;
    const account = await createConfirmedAccount(request, { firstName: 'Menor', lastName: 'Prueba' });
    await loginViaApi(request, account.email);
    return account;
  }

  test('16-year-old: guardian data required, guardian also gets the welcome mail', async ({ page }) => {
    const account = await incompleteAccount(page);
    const guardianEmail = uniqueEmail('tutor');
    await page.goto('/hazte-socio');
    await expect(page.getByRole('heading', { name: 'Paso 1 de 3: Datos' })).toBeVisible();
    await page.getByLabel('Fecha de nacimiento').fill(birthDateForAge(16));
    // Next without guardian data: errors on the guardian fields, no progress.
    await clickNext(page);
    await expect(page.getByText('Escribe el nombre completo del tutor o tutora.')).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Paso 1 de 3: Datos' })).toBeVisible();
    await fillDataStep(page, birthDateForAge(16), {
      fullName: 'Tutora Prueba',
      nif: validNif(),
      email: guardianEmail,
      phone: '600123456',
    });
    await clickNext(page);
    await expect(page.getByRole('heading', { name: 'Paso 2 de 3: Consentimientos' })).toBeVisible();
    await grantConsents(page);
    await clickNext(page);
    await expect(page.getByRole('heading', { name: 'Paso 3 de 3: Resumen y pago' })).toBeVisible();
    await submitPayment(page);
    await payInSimulator(page);
    await expectThankYou(page);

    await waitForMail(guardianEmail, WELCOME);
    await waitForMail(account.email, WELCOME);
    await page.goto('/cuenta?tab=socio');
    await expect(page.getByText('Estado:')).toContainText('Socio');
  });

  test('14-year-old: the guardian gives the consents and receives the mails', async ({ page }) => {
    await incompleteAccount(page);
    const guardianEmail = uniqueEmail('tutor14');
    await page.goto('/hazte-socio');
    await page.getByLabel('Fecha de nacimiento').fill(birthDateForAge(14));
    await expect(page.getByRole('group', { name: 'Datos del tutor o tutora' })).toBeVisible();
    await fillDataStep(page, birthDateForAge(14), {
      fullName: 'Tutor Catorce',
      nif: validNif(23456789),
      email: guardianEmail,
    });
    await clickNext(page);
    await grantConsents(page);
    await clickNext(page);
    await submitPayment(page);
    await payInSimulator(page);
    await expectThankYou(page);
    await waitForMail(guardianEmail, WELCOME);
    // Notification rule: a member older than 14 with own access is also mailed; this one is exactly 14, so check
    // the member state instead of asserting on the member's mailbox.
    await page.goto('/cuenta?tab=socio');
    await expect(page.getByText('Estado:')).toContainText('Socio');
  });
});

test.describe('Join (signed in, resume)', () => {
  test('cancelling in the simulator returns to the payment step and paying again works', async ({ page }) => {
    const request = page.context().request;
    const account = await createCompleteAccount(request, { birthDate: birthDateForAge(35) });
    await loginViaApi(request, account.email);

    await page.goto('/hazte-socio');
    await expect(page.getByRole('heading', { name: 'Paso 1 de 1: Resumen y pago' })).toBeVisible();
    await submitPayment(page);
    const firstCheckout = page.url();
    await cancelInSimulator(page);
    await expect(page).toHaveURL(/\/hazte-socio\?step=pago/);
    await expect(page.getByRole('heading', { name: 'Paso 1 de 1: Resumen y pago' })).toBeVisible();

    // /cuenta offers to finish the payment.
    await page.goto('/cuenta?tab=socio');
    await expect(page.getByText('Estado:')).toContainText('Pago iniciado');
    await expect(page.getByRole('link', { name: 'Terminar el pago' })).toBeVisible();
    await page.getByRole('link', { name: 'Terminar el pago' }).click();

    await submitPayment(page);
    // The stored open checkout is reused (no second session while the first is still open, D-032).
    expect(page.url()).toBe(firstCheckout);
    await payInSimulator(page);
    await expectThankYou(page);
    await waitForMail(account.email, WELCOME);
    expect(await countMails(account.email, WELCOME)).toBe(1);
  });

  test('a member who opens /hazte-socio is told they already are one', async ({ page }) => {
    const request = page.context().request;
    const account = await createCompleteAccount(request, { birthDate: birthDateForAge(29) });
    await loginViaApi(request, account.email);
    await page.goto('/hazte-socio');
    await submitPayment(page);
    await payInSimulator(page);
    await expectThankYou(page);
    await page.goto('/hazte-socio');
    await expect(page.getByText('Ya eres socio o socia.')).toBeVisible();
  });
});
