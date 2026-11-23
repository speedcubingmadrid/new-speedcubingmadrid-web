import { existsSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { request } from '@playwright/test';

const STATE_FILE = join(import.meta.dirname, '.last-run');

/**
 * Preconditions: the stack answers, and the `auth-ip` window (20 requests/minute per IP) left by a previous run has
 * expired (the server keeps that counter, this process does not know about it). Nothing is started or changed.
 */
export default async function globalSetup(config: { projects: { use: { baseURL?: string } }[] }): Promise<void> {
  const baseURL = config.projects[0]?.use.baseURL ?? process.env.E2E_BASE_URL ?? 'https://localhost';
  const ctx = await request.newContext({ baseURL, ignoreHTTPSErrors: true });
  try {
    const health = await ctx.get('/health').catch(() => null);
    if (!health?.ok()) {
      throw new Error(`The stack is not reachable at ${baseURL}/health. Start it first (docs/technical/local-development.md); the e2e suite never starts or restarts containers.`);
    }
  } finally {
    await ctx.dispose();
  }
  const mail = await fetch(`${process.env.E2E_MAILPIT_URL ?? 'http://localhost:8025'}/api/v1/info`).catch(() => null);
  if (!mail?.ok) throw new Error('Mailpit is not reachable at http://localhost:8025.');

  if (existsSync(STATE_FILE)) {
    const last = Number(readFileSync(STATE_FILE, 'utf8'));
    const remaining = last + 62_000 - Date.now();
    if (remaining > 0) await new Promise((resolve) => setTimeout(resolve, remaining));
  }
}
