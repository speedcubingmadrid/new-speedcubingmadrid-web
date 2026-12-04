import { expect, test, type Page } from '@playwright/test';
import { expectOnCheckout } from './simulator';

/**
 * Presses "Pagar con tarjeta" on the last step of `/hazte-socio` and waits for the simulator page.
 * An anonymous join is limited to 5 per hour per IP (`Membership:Join:RateLimitPerHour`, not changeable from the
 * tests): when the server answers 429 the test is skipped with an explicit reason instead of failing.
 */
export async function submitPayment(page: Page, opts: { anonymous?: boolean } = {}): Promise<void> {
  const joinCall = page.waitForResponse(
    (r) =>
      r.request().method() === 'POST' &&
      /\/api\/membership\/(join|checkout)$/.test(new URL(r.url()).pathname),
  );
  await page.getByRole('button', { name: 'Pagar con tarjeta' }).click();
  const response = await joinCall;
  if (response.status() === 429 && opts.anonymous) {
    test.skip(true, 'Anonymous join rate limit (5 per hour per IP) exhausted: wait for the window or raise Membership__Join__RateLimitPerHour.');
  }
  expect(response.status(), `join/checkout answered ${response.status()}`).toBeLessThan(400);
  await expectOnCheckout(page);
}

/** Thank-you page after a successful simulated payment. */
export async function expectThankYou(page: Page): Promise<void> {
  await expect(page).toHaveURL(/\/hazte-socio\/gracias\?session_id=/);
  await expect(page.getByText('¡Ya eres socio!')).toBeVisible({ timeout: 30_000 });
}
