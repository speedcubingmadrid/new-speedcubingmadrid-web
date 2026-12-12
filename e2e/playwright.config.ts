import { defineConfig } from '@playwright/test';

// Runs against the already running local Docker stack (see docs/technical/e2e-tests.md). Nothing here starts or
// stops containers. Browser: the installed Microsoft Edge by default (no Playwright browser download); E2E_BROWSER=chromium
// uses Playwright's own Chromium (CI: `npx playwright install --with-deps chromium`), any other value is a channel name
// (`chrome`, `msedge`, ...).
const baseURL = process.env.E2E_BASE_URL ?? 'https://localhost';
const browser = process.env.E2E_BROWSER ?? 'msedge';

export default defineConfig({
  testDir: './tests',
  globalSetup: './global-setup.ts',
  globalTeardown: './global-teardown.ts',
  timeout: 90_000,
  expect: { timeout: 15_000 },
  // One shared database and per-IP rate limiters (join, login, ALTCHA): files run one after another, and the tests
  // of a file run in order (they share the account they create).
  fullyParallel: false,
  workers: Number(process.env.E2E_WORKERS ?? 1),
  retries: process.env.CI ? 1 : 0,
  forbidOnly: Boolean(process.env.CI),
  reporter: [['list'], ['html', { open: 'never' }]],
  use: {
    baseURL,
    channel: browser === 'chromium' ? undefined : browser,
    ignoreHTTPSErrors: true,
    locale: 'es-ES',
    timezoneId: 'Europe/Madrid',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    actionTimeout: 15_000,
    navigationTimeout: 30_000,
    // The cookie notice is fixed to the bottom of every page and could cover buttons: start every test with it already
    // closed. 01-public-site checks the notice itself with an empty storage state.
    storageState: {
      cookies: [],
      origins: [{ origin: baseURL, localStorage: [{ name: 'ams-cookie-notice', value: '1' }] }],
    },
  },
  projects: [{ name: 'edge' }],
});
