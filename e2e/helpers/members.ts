import { expect, type Page } from '@playwright/test';
import { createCompleteAccount, csrfHeaders, loginViaApi, type TestAccount } from './accounts';
import { birthDateForAge } from './env';
import { apiCall } from './throttle';
import { payInSimulator } from './simulator';

/**
 * Fast setup of an active member: complete account (API), signed in on the page's context, checkout opened through
 * the API (signed-in checkouts are limited per account, not per IP) and paid in the real simulator page.
 */
export async function becomeMember(
  page: Page,
  opts: { birthDate?: string; firstName?: string; lastName?: string; email?: string } = {},
): Promise<TestAccount> {
  const request = page.context().request;
  const account = await createCompleteAccount(request, { birthDate: opts.birthDate ?? birthDateForAge(33), ...opts });
  await loginViaApi(request, account.email);
  const res = await apiCall(request, 'post', '/api/membership/checkout', { headers: await csrfHeaders(request) });
  expect(res.status(), `checkout: ${await res.text()}`).toBe(200);
  const { checkoutUrl } = (await res.json()) as { checkoutUrl: string };
  await page.goto(checkoutUrl);
  await payInSimulator(page);
  await expect(page.getByText('¡Ya eres socio!')).toBeVisible({ timeout: 30_000 });
  return account;
}
