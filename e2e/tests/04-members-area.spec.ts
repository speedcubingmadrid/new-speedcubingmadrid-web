import { createCompleteAccount, loginViaApi } from '../helpers/accounts';
import { expect, test } from '../helpers/fixtures';
import { becomeMember } from '../helpers/members';
import { countMails, waitForMail } from '../helpers/mailpit';
import { expectOnPortal } from '../helpers/simulator';

// Members area: self-service cancellation (D-050), "Mi cuenta > Socio" and the portal simulator (D-034).

test.describe('Members area', () => {
  test('a non-member sees nothing to cancel', async ({ page }) => {
    const account = await createCompleteAccount(page.context().request, { birthDate: '1990-05-05' });
    await loginViaApi(page.context().request, account.email);
    await page.goto('/area-socios/cancelar');
    await expect(page.getByText('No tienes ninguna cuota de socio activa, así que no hay nada que cancelar.')).toBeVisible();
    await expect(page.getByRole('link', { name: 'Hazte socio' }).last()).toBeVisible();
  });

  test('Galería: only members, from the menu; a non-member is invited to join', async ({ page, browser }) => {
    // A non-member (own browser context, so the two sessions do not mix).
    const other = await browser.newContext();
    try {
      const visitor = await other.newPage();
      const account = await createCompleteAccount(other.request, { birthDate: '1990-05-05' });
      await loginViaApi(other.request, account.email);
      await visitor.goto('/galerias');
      await expect(visitor.getByText('Las galerías son solo para socios y socias.')).toBeVisible();
    } finally {
      await other.close();
    }

    await becomeMember(page);
    await page.goto('/');
    await page.getByRole('navigation', { name: 'Principal' }).getByRole('link', { name: 'Galería' }).click();
    await expect(page).toHaveURL(/\/galerias$/);
    await expect(page.getByRole('heading', { name: 'Galerías', level: 1 })).toBeVisible();
    // The dev stack has no Drive folder, so nothing is published.
    await expect(page.getByText('Todavía no hay galerías publicadas.')).toBeVisible();
    await page.goto('/galerias/no-existe-2027');
    await expect(page.getByText('No hemos encontrado esta galería.')).toBeVisible();
  });

  test('Mi cuenta > Liga explains how to take part without a WCA ID', async ({ page }) => {
    const account = await createCompleteAccount(page.context().request, { birthDate: '1990-05-05' });
    await loginViaApi(page.context().request, account.email);
    await page.goto('/cuenta');
    await page.getByRole('tab', { name: 'Liga' }).click();
    await expect(page.getByRole('heading', { name: 'Liga AMS', level: 2 })).toBeVisible();
    await expect(page.getByRole('link', { name: 'Ver la clasificación' })).toHaveAttribute('href', '/liga');
    await expect(page.getByRole('heading', { name: 'División Familiares', level: 3 })).toBeVisible();
    await expect(page.getByText('Para pedirlo necesitas tener vinculado tu WCA ID')).toBeVisible();
    await expect(page.getByRole('button', { name: 'Pedir entrar en Familiares' })).toHaveCount(0);
  });

  test('cancel at period end, keep the membership, one mail each @smoke', async ({ page }) => {
    const account = await becomeMember(page);

    await page.goto('/area-socios/cancelar');
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();
    await expect(page.locator('strong', { hasText: 'seguirás siendo socio o socia hasta el' })).toBeVisible();

    // "No, volver" closes the dialog without doing anything.
    await page.getByRole('button', { name: 'Cancelar mi suscripción' }).click();
    const dialog = page.getByRole('dialog', { name: '¿Cancelar tu suscripción?' });
    await expect(dialog).toBeVisible();
    await dialog.getByRole('button', { name: 'No, volver' }).click();
    await expect(dialog).toBeHidden();
    expect(await countMails(account.email, 'Hemos programado la baja')).toBe(0);

    await page.getByRole('button', { name: 'Cancelar mi suscripción' }).click();
    await dialog.getByRole('button', { name: 'Sí, cancelar' }).click();
    await expect(page.getByText('Tu baja queda programada: seguirás siendo socio o socia hasta el')).toBeVisible();
    await expect(page.getByText('Tu baja está programada para el')).toBeVisible();

    // Still a member while the cancellation is scheduled.
    await page.goto('/cuenta?tab=socio');
    await expect(page.getByText('Estado:')).toContainText('Socio (baja programada)');
    await expect(page.getByText(/Tu cuota termina el/)).toBeVisible();

    await page.goto('/area-socios/cancelar');
    await page.getByRole('button', { name: 'Mantener mi cuota' }).click();
    await expect(page.getByText('Listo: tu cuota se mantiene y se renovará automáticamente.')).toBeVisible();
    await expect(page.getByRole('button', { name: 'Cancelar mi suscripción' })).toBeVisible();

    await page.goto('/cuenta?tab=socio');
    await expect(page.getByText('Estado:')).toContainText('Socio');
    await expect(page.getByText('Estado:')).not.toContainText('baja programada');
    await expect(page.getByText(/Se renueva el/)).toBeVisible();

    // Each mail was queued exactly once (D-050: the in-process event makes the later real webhook a no-op).
    await waitForMail(account.email, 'Hemos programado la baja de tu cuota');
    await waitForMail(account.email, 'Tu cuota de socio sigue activa');
    expect(await countMails(account.email, 'Hemos programado la baja de tu cuota')).toBe(1);
    expect(await countMails(account.email, 'Tu cuota de socio sigue activa')).toBe(1);
  });

  test('Mi cuenta > Socio shows state and receipt; the portal simulator manages the payment', async ({ page }) => {
    await becomeMember(page);
    await page.goto('/cuenta?tab=socio');
    await expect(page.getByRole('heading', { name: 'Socio', level: 2 })).toBeVisible();
    await expect(page.getByText('Estado:')).toContainText('Socio');
    await expect(page.getByRole('heading', { name: 'Recibos' })).toBeVisible();
    const receipts = page.getByRole('table').getByRole('row');
    await expect(receipts).toHaveCount(2); // header + one payment
    await expect(page.getByRole('cell', { name: 'Pagado' })).toBeVisible();
    await expect(page.getByRole('cell', { name: /10,00/ })).toBeVisible();

    await page.getByRole('button', { name: 'Gestionar pago' }).click();
    await expectOnPortal(page);
    await expect(page.getByText('se renueva automáticamente')).toBeVisible();

    // Schedule and undo the cancellation from the portal.
    await page.getByRole('button', { name: 'Programar baja al final del periodo' }).click();
    await expect(page.getByText('Hecho: cancel.')).toBeVisible();
    await expect(page.getByText('baja programada al final del periodo')).toBeVisible();
    await page.getByRole('button', { name: 'Reactivar' }).click();
    await expect(page.getByText('Hecho: reactivate.')).toBeVisible();
    await expect(page.getByText('se renueva automáticamente')).toBeVisible();

    // A failed renewal puts the account in "pago pendiente"; a renewal brings it back with a second receipt.
    await page.getByRole('button', { name: 'Simular fallo de renovación' }).click();
    await expect(page.getByText('Hecho: fail.')).toBeVisible();
    await page.getByRole('link', { name: 'Volver' }).click();
    await expect(page).toHaveURL(/\/cuenta/);
    await page.goto('/cuenta?tab=socio');
    await expect(page.getByText('Estado:')).toContainText('Pago pendiente');
    await expect(page.getByText('No hemos podido cobrar tu renovación.')).toBeVisible();

    await page.getByRole('button', { name: 'Gestionar pago' }).click();
    await page.getByRole('button', { name: 'Simular renovación' }).click();
    await expect(page.getByText('Hecho: renew.')).toBeVisible();
    await page.getByRole('link', { name: 'Volver' }).click();
    await page.goto('/cuenta?tab=socio');
    await expect(page.getByText('Estado:')).toContainText('Socio');
    await expect(page.getByRole('table').getByRole('row')).toHaveCount(3); // header + two payments
  });
});
