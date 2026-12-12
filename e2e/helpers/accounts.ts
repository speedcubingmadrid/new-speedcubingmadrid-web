import { expect, type APIRequestContext, type Page } from '@playwright/test';
import { solveAltcha } from './altcha';
import { PASSWORD, uniqueEmail } from './env';
import { linkIn, waitForMail } from './mailpit';
import { apiCall } from './throttle';
import { validNif } from './forms';

export interface TestAccount {
  email: string;
  password: string;
  firstName: string;
  lastName: string;
}

/** `/confirmar-correo?token=...` link of the confirmation mail, consumed through the API. */
export async function confirmEmailViaMail(request: APIRequestContext, email: string): Promise<void> {
  const mail = await waitForMail(email, 'Confirma tu correo');
  const token = new URL(linkIn(mail, /confirmar-correo/)).searchParams.get('token');
  const res = await apiCall(request, 'post', '/api/auth/confirm-email', { data: { token } });
  expect(res.status(), 'confirm-email').toBe(200);
}

/** Signs in through the API; the cookies stay in `request` (and in its browser context when it is `context.request`). */
export async function loginViaApi(request: APIRequestContext, email: string, password = PASSWORD): Promise<void> {
  const res = await apiCall(request, 'post', '/api/auth/login', {
    data: { email, password, rememberMe: false, altcha: null, returnUrl: null },
  });
  expect(res.status(), `login ${email}: ${await res.text()}`).toBe(200);
}

/** Header + token for a state-changing call of the signed-in user (the antiforgery token is bound to the user). */
export async function csrfHeaders(request: APIRequestContext): Promise<Record<string, string>> {
  const res = await apiCall(request, 'get', '/api/auth/csrf');
  const body = (await res.json()) as { headerName: string; token: string };
  return { [body.headerName]: body.token };
}

/**
 * Fast setup: plain registration (name + e-mail + password only, so the profile is **incomplete**), e-mail confirmed
 * through the Mailpit link. Does not sign in. Pass `page.context().request` to share cookies with the page.
 */
export async function createConfirmedAccount(
  request: APIRequestContext,
  overrides: Partial<TestAccount> = {},
): Promise<TestAccount> {
  const account: TestAccount = {
    email: overrides.email ?? uniqueEmail('acc'),
    password: overrides.password ?? PASSWORD,
    firstName: overrides.firstName ?? 'Prueba',
    lastName: overrides.lastName ?? 'Automática',
  };
  const res = await apiCall(request, 'post', '/api/auth/register', {
    data: { ...account, altcha: await solveAltcha(request) },
  });
  expect(res.status(), `register ${account.email}`).toBe(202);
  await confirmEmailViaMail(request, account.email);
  return account;
}

/** Fully registered account (birth date + consents, like the real `/registro` form) via `POST /api/membership/register`. */
export async function createCompleteAccount(
  request: APIRequestContext,
  opts: { birthDate: string; email?: string; firstName?: string; lastName?: string },
): Promise<TestAccount> {
  const account: TestAccount = {
    email: opts.email ?? uniqueEmail('full'),
    password: PASSWORD,
    firstName: opts.firstName ?? 'Completa',
    lastName: opts.lastName ?? 'Automática',
  };
  const texts = (await (await request.get('/api/membership/consent-texts')).json()) as {
    type: string;
    textVersion: string;
  }[];
  const res = await apiCall(request, 'post', '/api/membership/register', {
    data: {
      ...account,
      birthDate: opts.birthDate,
      nif: validNif(),
      consents: texts.map((t) => ({
        type: t.type,
        granted: t.type === 'data_processing',
        textVersion: t.textVersion,
      })),
      altcha: await solveAltcha(request),
    },
  });
  expect(res.status(), `membership/register ${account.email}: ${await res.text()}`).toBe(202);
  await confirmEmailViaMail(request, account.email);
  return account;
}

/** Signs in through the real login form and waits for the redirect. */
export async function loginViaUi(page: Page, account: Pick<TestAccount, 'email' | 'password'>): Promise<void> {
  await page.goto('/acceder');
  await page.getByLabel('Correo electrónico').fill(account.email);
  await page.getByLabel('Contraseña', { exact: true }).fill(account.password);
  await page.getByRole('button', { name: 'Entrar' }).click();
  await expect(page).not.toHaveURL(/\/acceder/);
}
