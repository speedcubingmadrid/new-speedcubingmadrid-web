import { expect, type Page } from '@playwright/test';
import { totp } from './totp';

/**
 * Turns on two-step verification of the signed-in member through Mi cuenta > Acceso (password asked, TOTP computed
 * here). Returns the shown secret. The page must already carry the member session.
 */
export async function enableTwoFactorViaUi(page: Page, password: string): Promise<string> {
  await page.goto('/cuenta#acceso');
  await page.getByRole('button', { name: 'Activar la verificación en dos pasos' }).click();
  await page.locator('#tf-start-pass').fill(password);
  await page.getByRole('button', { name: 'Continuar' }).click();
  await expect(page.getByRole('img', { name: /código QR/i })).toBeVisible();
  const secret = ((await page.locator('code.totp-secret').textContent()) ?? '').replace(/\s/g, '');
  await page.locator('#tf-confirm-code').fill(totp(secret));
  await page.getByRole('button', { name: 'Activar', exact: true }).click();
  await expect(page.getByRole('heading', { name: 'Tus códigos de recuperación' })).toBeVisible();
  await page.getByRole('button', { name: 'Ya los he guardado' }).click();
  await expect(page.getByText('Verificación en dos pasos activada.').first()).toBeVisible();
  return secret;
}
