import { test as base, expect, type Page } from '@playwright/test';
import { awaitAuthBudget, isAuthIpPath, noteAuthHit } from './throttle';

/**
 * Base `test` of the suite, with two automatic fixtures:
 * - `consoleGuard` collects `console` and `pageerror` events of every page of the test and fails it when any reports
 *   a Content Security Policy violation (CSP uses build-time hashes, D-055: an inline script/style that no longer
 *   matches shows up here first).
 * - `rateGuard` records the browser's `auth-ip` requests and makes the test wait until the last minute has budget
 *   left (see throttle.ts).
 */
export const test = base.extend<{ consoleGuard: string[]; rateGuard: void }>({
  consoleGuard: [
    async ({ context }, use) => {
      const violations: string[] = [];
      const watch = (page: Page) => {
        page.on('console', (msg) => {
          const text = msg.text();
          if (/Content Security Policy|violates the following/i.test(text)) {
            violations.push(`[${page.url()}] ${text}`);
          }
        });
        page.on('pageerror', (error) => {
          if (/Content Security Policy/i.test(error.message)) {
            violations.push(`[${page.url()}] pageerror: ${error.message}`);
          }
        });
      };
      context.pages().forEach(watch);
      context.on('page', watch);
      await use(violations);
      expect(violations, 'CSP violations in the browser console').toEqual([]);
    },
    { auto: true },
  ],
  rateGuard: [
    async ({ context }, use) => {
      await awaitAuthBudget(8);
      context.on('request', (request) => {
        if (isAuthIpPath(request.url())) noteAuthHit();
      });
      await use();
    },
    { auto: true },
  ],
});

export { expect };
