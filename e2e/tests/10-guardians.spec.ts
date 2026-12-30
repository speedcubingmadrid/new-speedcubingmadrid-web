import type { Browser, Page } from '@playwright/test';
import { createCompleteAccount, loginViaApi, type TestAccount } from '../helpers/accounts';
import { birthDateForAge, PASSWORD, uniqueEmail } from '../helpers/env';
import { expect, test } from '../helpers/fixtures';
import { linkIn, waitForMail } from '../helpers/mailpit';
import { awaitAuthBudget, isAuthIpPath, noteAuthHit } from '../helpers/throttle';
import { alphaToken, capitalised } from '../helpers/names';

// Guardianships (phase 1b, D-075): a parent adds a child account, acts on it, invites a second guardian and gives the
// child its own access. Every test creates its own people, so the specs do not depend on each other.

async function newAdult(page: Page, tag: string): Promise<TestAccount> {
  return createCompleteAccount(page.context().request, {
    birthDate: birthDateForAge(40),
    email: uniqueEmail(tag),
    firstName: 'Tutor',
    lastName: `Tut-${capitalised(alphaToken(9))}`,
  });
}

/**
 * Signs the guardian in, ticks "Tengo hijos" in Datos (the "Hijos y tutores" tab only shows then) and adds a child of
 * `age`. Returns the child's first name; the page stays on the list of children.
 */
async function addChild(page: Page, guardian: TestAccount, age = 10): Promise<string> {
  const firstName = `Peque${capitalised(alphaToken(6))}`;
  await loginViaApi(page.context().request, guardian.email);
  await page.goto('/cuenta');
  await expect(page.getByRole('tab', { name: 'Hijos y tutores' })).toHaveCount(0);
  await page.getByLabel('Tengo hijos o hijas menores de edad').check();
  await page.getByRole('tab', { name: 'Hijos y tutores' }).click();
  await expect(page.getByRole('heading', { name: 'Hijos y tutores', level: 2 })).toBeVisible();
  await expect(page.getByText('Todavía no gestionas la cuenta de ningún hijo.')).toBeVisible();

  await page.getByLabel('Nombre', { exact: true }).fill(firstName);
  await page.getByLabel('Apellidos').fill(`Hijo-${capitalised(alphaToken(8))}`);
  await page.getByLabel('Fecha de nacimiento').fill(birthDateForAge(age));
  await page.getByRole('button', { name: 'Añadir hijo' }).click();
  await expect(page.getByText('Cuenta creada. Entra en ella para completar sus datos.')).toBeVisible();
  await expect(page.getByText('Sin acceso propio')).toBeVisible();
  return firstName;
}

/** {@link addChild}, then enters the child's account. */
async function addChildAndEnter(page: Page, guardian: TestAccount): Promise<string> {
  const firstName = await addChild(page, guardian);
  await page.getByRole('button', { name: 'Entrar en su cuenta' }).click();
  await expect(page.getByText('Estás gestionando la cuenta de')).toBeVisible();
  return firstName;
}

/** A second browser (another person). Its `/api/auth` requests count against the same per-IP budget as the main page. */
async function newPersonPage(browser: Browser): Promise<Page> {
  const context = await browser.newContext({ ignoreHTTPSErrors: true });
  context.on('request', (request) => {
    if (isAuthIpPath(request.url())) noteAuthHit();
  });
  await awaitAuthBudget(8);
  return context.newPage();
}

test.describe('Hijos y tutores', () => {
  // These tests wait on purpose for the per-IP auth budget (two adults, two browsers): slower CI runners need more than 90 s.
  test.describe.configure({ timeout: 180_000 });

  test('a parent adds a child, acts on it and a second guardian accepts @smoke', async ({ page, browser }) => {
    // Both adults exist before anyone signs in: creating an account reuses the page's request context.
    const parent = await newAdult(page, 'tut1');
    const other = await newAdult(page, 'tut2');
    const childName = await addChildAndEnter(page, parent);

    // Acting on the child: the own sign-in tab, "Tengo hijos" and the data export are hidden, the header says whose account it is.
    await expect(page.getByRole('tab', { name: 'Acceso' })).toHaveCount(0);
    await expect(page.getByRole('button', { name: `Cuenta de ${childName}` })).toBeVisible();
    await page.getByRole('tab', { name: 'Datos', exact: true }).click();
    await expect(page.getByRole('heading', { name: 'Datos personales' })).toBeVisible();
    await expect(page.getByLabel('Tengo hijos o hijas menores de edad')).toHaveCount(0);
    await expect(page.getByRole('heading', { name: 'Exportar y borrar mis datos' })).toHaveCount(0);

    // Invite a second guardian.
    await page.getByRole('tab', { name: 'Hijos y tutores' }).click();
    await page.getByLabel('Correo del otro tutor').fill(other.email);
    await page.getByRole('button', { name: 'Enviar invitación' }).first().click();
    await expect(page.getByText(`Invitación enviada a ${other.email}.`)).toBeVisible();
    await expect(page.getByText('Invitaciones pendientes')).toBeVisible();

    const invitation = await waitForMail(other.email, 'Te invitan a ser tutor de una cuenta de AMS');
    const link = linkIn(invitation, /\/tutela\?token=[^\s"<]+/);

    const otherPage = await newPersonPage(browser);
    try {
      await loginViaApi(otherPage.context().request, other.email);
      await otherPage.goto(link);
      await expect(otherPage.getByText('Te han invitado a ser tutor de la cuenta de')).toBeVisible();
      await otherPage.getByRole('button', { name: 'Aceptar la tutela' }).click();
      await expect(otherPage.getByText(/Ya eres tutor de la cuenta de/)).toBeVisible();
    } finally {
      await otherPage.context().close();
    }
    await waitForMail(parent.email, `Hay un nuevo tutor en la cuenta de ${childName}`);

    // Back to the own account.
    await page.getByRole('button', { name: 'Volver a mi cuenta' }).click();
    await expect(page.getByText('Estás gestionando la cuenta de')).toHaveCount(0);
    await expect(page.getByRole('tab', { name: 'Acceso' })).toBeVisible();
  });

  test('the child gets its own access and signs in by itself', async ({ page, browser }) => {
    const parent = await newAdult(page, 'tut3');
    const childName = await addChildAndEnter(page, parent);
    await page.getByRole('tab', { name: 'Hijos y tutores' }).click();

    const childEmail = uniqueEmail('hijo');
    await page.getByLabel(`Correo de ${childName}`).fill(childEmail);
    await page.getByRole('button', { name: 'Enviar invitación' }).last().click();
    await expect(page.getByText(`Le hemos enviado el enlace a ${childEmail}.`)).toBeVisible();

    const mail = await waitForMail(childEmail, 'Crea tu contraseña de AMS');
    const link = linkIn(mail, /\/acceso-propio\?token=[^\s"<]+/);

    const childPage = await newPersonPage(browser);
    try {
      await childPage.goto(link);
      await expect(childPage.getByText(childEmail)).toBeVisible();
      await childPage.getByLabel('Contraseña', { exact: true }).fill(PASSWORD);
      await childPage.getByLabel('Repite la contraseña').fill(PASSWORD);
      await childPage.getByRole('button', { name: 'Crear mi contraseña' }).click();
      await expect(childPage).toHaveURL(/\/cuenta/);
      await expect(childPage.getByText(`Hola, ${childName}.`)).toBeVisible();
      // Its own account: no guardian banner.
      await expect(childPage.getByText('Estás gestionando la cuenta de')).toHaveCount(0);
    } finally {
      await childPage.context().close();
    }
  });

  test('a parent makes a child a member from Hijos y tutores', async ({ page }) => {
    const parent = await newAdult(page, 'tut5');
    const childName = await addChild(page, parent, 12);

    // "Hacerle socio": Hazte socio opens in the child's account (acting as it).
    await page.getByRole('button', { name: 'Hacerle socio' }).click();
    await expect(page).toHaveURL(/\/hazte-socio/);
    await expect(page.getByTestId('join-acting')).toContainText(`Estás haciendo socio a ${childName}`);
    await expect(page.getByLabel('Nombre completo del tutor o tutora')).toHaveValue(`${parent.firstName} ${parent.lastName}`);

    // Back to the own account, on the list of children; Hazte socio is then for oneself, with no choice.
    await page.getByRole('button', { name: 'Volver a mi cuenta' }).click();
    await expect(page.getByRole('heading', { name: 'Hijos y tutores', level: 2 })).toBeVisible();
    await expect(page.getByText('Estás gestionando la cuenta de')).toHaveCount(0);
    await page.goto('/hazte-socio');
    await expect(page.getByRole('heading', { name: /^Paso 1 de/ })).toBeVisible();
    await expect(page.getByTestId('join-acting')).toHaveCount(0);
  });
});
