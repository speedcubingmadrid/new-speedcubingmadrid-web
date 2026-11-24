import type { Page } from '@playwright/test';
import { createCompleteAccount, loginViaApi, loginViaUi, type TestAccount } from '../helpers/accounts';
import { waitForAltcha } from '../helpers/forms';
import { solveAltcha } from '../helpers/altcha';
import { adminLogin } from '../helpers/admin';
import { birthDateForAge, uniqueEmail } from '../helpers/env';
import { expect, test } from '../helpers/fixtures';
import { waitForMail } from '../helpers/mailpit';
import { alphaToken, capitalised } from '../helpers/names';
import { apiCall } from '../helpers/throttle';
import { enableTwoFactorViaUi } from '../helpers/twofactor';

// Board-only "Seguridad de la cuenta" on the person file (A7, D-058): reset of two-step verification, close all
// sessions and unlock. Every test creates its own member, so the specs do not depend on each other.
// Not covered here: the re-auth modal. The dev admin login is always "recent", so it never appears (unit-tested in
// `panel/src/api/reauth.test.ts`).

interface Member {
  account: TestAccount;
  fullName: string;
}

async function newMember(page: Page, tag: string): Promise<Member> {
  const lastName = `Seg-${capitalised(alphaToken(9))}`;
  const account = await createCompleteAccount(page.context().request, {
    birthDate: birthDateForAge(30),
    email: uniqueEmail(tag),
    firstName: 'Cuenta',
    lastName,
  });
  return { account, fullName: `Cuenta ${lastName}` };
}

/** Board signs in through the dev login (own browser context) and opens the person file of `member`. */
async function openFileAsBoard(boardPage: Page, member: Member, adminEmail: string): Promise<void> {
  await adminLogin(boardPage, { email: adminEmail, name: 'Admin E2E', role: 'board' });
  await boardPage.getByRole('link', { name: 'Personas' }).click();
  await boardPage.getByLabel('Buscar').fill(member.account.email);
  await boardPage.getByRole('link', { name: member.fullName }).click();
  await expect(boardPage.getByRole('heading', { name: member.fullName, level: 2 })).toBeVisible();
  await expect(boardPage.getByRole('heading', { name: 'Seguridad de la cuenta' })).toBeVisible();
}

const LOGIN_BODY = (email: string, password: string, altcha: string | null = null) => ({
  data: { email, password, rememberMe: false, altcha, returnUrl: null },
});

test.describe('Admin: seguridad de la cuenta', () => {
  test('board resets the two-step verification of a member who lost it @smoke', async ({ page, browser }) => {
    const member = await newMember(page, 'tfa');
    const request = page.context().request;
    await loginViaApi(request, member.account.email);
    await enableTwoFactorViaUi(page, member.account.password);

    const boardContext = await browser.newContext({ ignoreHTTPSErrors: true });
    try {
      const board = await boardContext.newPage();
      const adminEmail = uniqueEmail('admin');
      await openFileAsBoard(board, member, adminEmail);

      await expect(board.getByText('Activada (10 códigos de recuperación)')).toBeVisible();
      await board.getByRole('button', { name: 'Restablecer verificación en dos pasos' }).click();
      const dialog = board.getByRole('dialog', { name: 'Restablecer la verificación en dos pasos' });
      await expect(dialog.getByText('Comprueba la identidad de la persona por otra vía')).toBeVisible();

      // Wrong user name: the confirm button stays disabled and nothing happens.
      const submit = dialog.getByRole('button', { name: 'Restablecer' });
      const typed = dialog.getByLabel(/Escribe el usuario/);
      await typed.fill('otro-usuario');
      await dialog.getByLabel('Motivo').fill('Perdió el móvil y los códigos (E2E)');
      await expect(submit).toBeDisabled();

      // Right user name (shown inside the label of the field) + reason.
      const labelText = (await dialog.locator('label', { hasText: 'Escribe el usuario' }).textContent()) ?? '';
      const username = /«(.+)»/.exec(labelText)?.[1];
      expect(username, 'user name in the confirmation label').toBeTruthy();
      await typed.fill(username!);
      await expect(submit).toBeEnabled();
      await submit.click();
      await expect(board.getByText('Verificación en dos pasos restablecida.')).toBeVisible();
      await expect(dialog).toBeHidden();
      await expect(board.getByText('Desactivada', { exact: true })).toBeVisible();
      await expect(board.getByRole('button', { name: 'Restablecer verificación en dos pasos' })).toBeDisabled();

      // The member is told by mail.
      const mail = await waitForMail(member.account.email, 'Verificación en dos pasos desactivada');
      expect(mail.To.map((t) => t.Address)).toEqual([member.account.email]);

      // Their session is gone and the password alone is enough now.
      expect((await request.get('/api/me')).status()).toBe(401);
      const memberContext = await browser.newContext({ ignoreHTTPSErrors: true });
      try {
        const memberPage = await memberContext.newPage();
        await loginViaUi(memberPage, member.account);
        await expect(memberPage).toHaveURL(/\/cuenta/);
      } finally {
        await memberContext.close();
      }

      // The action is in the file's Historial with its reason.
      await board.reload();
      await board.getByRole('tab', { name: 'Historial' }).click();
      const row = board.getByRole('row', { name: /Perdió el móvil y los códigos \(E2E\)/ });
      await expect(row.first()).toBeVisible();
      await expect(row.first()).toContainText(adminEmail);
    } finally {
      await boardContext.close();
    }
  });

  test('board closes every session of a signed-in member', async ({ page, browser }) => {
    const member = await newMember(page, 'ses');
    const request = page.context().request;
    await loginViaApi(request, member.account.email);
    await page.goto('/cuenta');
    await expect(page.getByText('Hola,')).toBeVisible();

    const boardContext = await browser.newContext({ ignoreHTTPSErrors: true });
    try {
      const board = await boardContext.newPage();
      await openFileAsBoard(board, member, uniqueEmail('admin'));
      await expect(board.getByText('Desactivada', { exact: true })).toBeVisible();
      await board.getByRole('button', { name: 'Cerrar todas las sesiones' }).click();
      const dialog = board.getByRole('dialog', { name: 'Cerrar todas las sesiones' });

      // A reason is required (3-200 characters).
      await dialog.getByLabel('Motivo').fill('x');
      await dialog.getByRole('button', { name: 'Cerrar sesiones' }).click();
      await expect(dialog.getByText(/entre 3 y 200|al menos 3|3 caracteres/i).first()).toBeVisible();
      await dialog.getByLabel('Motivo').fill('Dispositivo perdido (E2E)');
      await dialog.getByRole('button', { name: 'Cerrar sesiones' }).click();
      await expect(board.getByText('Sesiones cerradas.')).toBeVisible();
      await expect(board.getByRole('button', { name: 'Cerrar todas las sesiones' })).toBeDisabled();
    } finally {
      await boardContext.close();
    }

    // The member's next page load is signed out.
    await page.goto('/cuenta');
    await expect(page).toHaveURL(/\/acceder/);
    expect((await request.get('/api/me')).status()).toBe(401);
  });

  test('board unlocks an account locked by failed logins', async ({ page, browser }) => {
    // About 15 auth-ip requests (5 failures, 4 ALTCHA challenges, setup): the pacing may wait for the minute window.
    test.setTimeout(180_000);
    const member = await newMember(page, 'lock');
    const request = page.context().request;
    // Five wrong passwords lock the account for 15 minutes (the same generic answer hides it). From the third failure
    // of this IP + e-mail the login asks for an ALTCHA solution, and an attempt without it does not count.
    for (let i = 0; i < 5; i++) {
      const altcha = i >= 3 ? await solveAltcha(request) : null;
      const res = await apiCall(
        request,
        'post',
        '/api/auth/login',
        LOGIN_BODY(member.account.email, 'contraseña-equivocada', altcha),
      );
      expect(res.status()).toBe(401);
    }
    const locked = await apiCall(
      request,
      'post',
      '/api/auth/login',
      LOGIN_BODY(member.account.email, member.account.password, await solveAltcha(request)),
    );
    expect(locked.status(), 'right password while locked').not.toBe(200);

    const boardContext = await browser.newContext({ ignoreHTTPSErrors: true });
    try {
      const board = await boardContext.newPage();
      await openFileAsBoard(board, member, uniqueEmail('admin'));
      await expect(board.getByText(/^Sí, hasta las/)).toBeVisible();
      await board.getByRole('button', { name: 'Desbloquear cuenta' }).click();
      const dialog = board.getByRole('dialog', { name: 'Desbloquear la cuenta' });
      await dialog.getByLabel('Motivo').fill('Se equivocó de contraseña (E2E)');
      await dialog.getByRole('button', { name: 'Desbloquear' }).click();
      await expect(board.getByText('Cuenta desbloqueada.')).toBeVisible();
      await expect(board.getByRole('button', { name: 'Desbloquear cuenta' })).toBeDisabled();
    } finally {
      await boardContext.close();
    }

    // The unlock clears the account lockout, not the in-memory failure counter of this IP + e-mail, so the login form
    // still asks for the ALTCHA check (it appears after the first submit) for up to 15 minutes.
    await page.goto('/acceder');
    await page.getByLabel('Correo electrónico').fill(member.account.email);
    await page.getByLabel('Contraseña', { exact: true }).fill(member.account.password);
    await page.getByRole('button', { name: 'Entrar' }).click();
    await waitForAltcha(page);
    await page.getByRole('button', { name: 'Entrar' }).click();
    await expect(page).toHaveURL(/\/cuenta/);
  });
});
