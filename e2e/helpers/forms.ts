import { expect, type Page } from '@playwright/test';
import type { TestAccount } from './accounts';

/** Pieces shared by the `/registro` and `/hazte-socio` wizards (they use the same step components). */

export interface Guardian {
  fullName: string;
  nif: string;
  email: string;
  phone?: string;
}

export async function fillAccountStep(page: Page, a: TestAccount): Promise<void> {
  await page.getByLabel('Nombre', { exact: true }).fill(a.firstName);
  await page.getByLabel('Apellidos').fill(a.lastName);
  await page.getByLabel('Correo electrónico').fill(a.email);
  await page.getByLabel('Contraseña').fill(a.password);
}

export async function fillDataStep(page: Page, birthDate: string, guardian?: Guardian): Promise<void> {
  await page.getByLabel('Fecha de nacimiento').fill(birthDate);
  // Adults must give their own NIF (shown once the birth date says 18+; optional and left blank for minors).
  if (!guardian) await page.getByLabel('NIF / NIE', { exact: true }).fill(validNif());
  if (guardian) {
    await page.getByLabel('Nombre completo del tutor o tutora').fill(guardian.fullName);
    await page.getByLabel('NIF / NIE del tutor o tutora').fill(guardian.nif);
    await page.getByLabel('Correo del tutor o tutora').fill(guardian.email);
    if (guardian.phone) await page.getByLabel('Teléfono del tutor o tutora').fill(guardian.phone);
  }
}

/** Ticks the mandatory data-processing consent (and optionally the others) of a wizard consents step. */
export async function grantConsents(
  page: Page,
  extra: ('telegram' | 'photos' | 'publish_data' | 'newsletter')[] = [],
): Promise<void> {
  const dataProcessing = page.locator('#reg-consent-data_processing');
  await expect(dataProcessing).toBeVisible();
  await dataProcessing.check();
  for (const type of extra) await page.locator(`#reg-consent-${type}`).check();
}

/** Waits for the real ALTCHA widget (proof of work in a Web Worker) to finish. */
export async function waitForAltcha(page: Page): Promise<void> {
  await expect(page.getByText('Verificación completada.')).toBeVisible({ timeout: 60_000 });
}

export async function clickNext(page: Page): Promise<void> {
  await page.getByRole('button', { name: 'Siguiente' }).click();
}

/** Valid test NIF (letter computed with the mod-23 rule). */
export function validNif(num = 12345678): string {
  const letters = 'TRWAGMYFPDXBNJZSQVHLCKE';
  return `${num}${letters[num % 23]}`;
}
