import { expect, type Page } from '@playwright/test';

export type AdminRole = 'board' | 'content_editor';

/**
 * Development admin login (`/api/dev/admin-login`, D-038): fills the real form and lands on the panel. The
 * admin session is independent of the member session of the same browser context.
 */
export async function adminLogin(
  page: Page,
  opts: { email?: string; name?: string; role?: AdminRole } = {},
): Promise<void> {
  await page.goto('/api/dev/admin-login');
  if (opts.email) await page.getByLabel('Correo').fill(opts.email);
  if (opts.name) await page.getByLabel('Nombre').fill(opts.name);
  await page.getByLabel('Rol').selectOption(opts.role ?? 'board');
  await page.getByRole('button', { name: 'Entrar' }).click();
  await expect(page).toHaveURL(/\/admin\/?$/);
}
