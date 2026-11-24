import { expect, type Page } from '@playwright/test';

/** Pages of the local Stripe simulator (`/api/dev/stripe/...`, D-034). */

export async function expectOnCheckout(page: Page): Promise<void> {
  await expect(page).toHaveURL(/\/api\/dev\/stripe\/checkout\//);
  await expect(page.getByText('Simulador de pago — no es Stripe')).toBeVisible();
}

/** "Pagar (tarjeta correcta)": the webhook handlers run in-process and the browser returns to the success URL. */
export async function payInSimulator(page: Page): Promise<void> {
  await expectOnCheckout(page);
  await page.getByRole('button', { name: 'Pagar (tarjeta correcta)' }).click();
}

export async function declineInSimulator(page: Page): Promise<void> {
  await expectOnCheckout(page);
  await page.getByRole('button', { name: 'Pago rechazado' }).click();
  await expect(page.getByText('Pago rechazado (simulado)')).toBeVisible();
}

export async function cancelInSimulator(page: Page): Promise<void> {
  await expectOnCheckout(page);
  await page.getByRole('button', { name: 'Cancelar' }).click();
}

export async function expectOnPortal(page: Page): Promise<void> {
  await expect(page).toHaveURL(/\/api\/dev\/stripe\/portal\//);
  await expect(page.getByRole('heading', { name: 'Simulador del portal de cliente' })).toBeVisible();
}
