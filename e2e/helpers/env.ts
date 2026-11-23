/** Shared constants of the suite. */
export const MAILPIT_URL = process.env.E2E_MAILPIT_URL ?? 'http://localhost:8025';

/** Meets the 12-character minimum and is unlikely to be in the HIBP corpus. */
export const PASSWORD = 'Correcto-Caballo-Pila-7731';

export const RUN_ID = Date.now().toString(36);
let counter = 0;

/** Unique e-mail per call. The staging allow-list only mails `@example.com`, `@example.org` and `@test.local`. */
export function uniqueEmail(tag = 'u'): string {
  counter += 1;
  return `e2e-${Date.now()}-${RUN_ID}-${tag}${counter}@example.com`;
}

/** Birth date (yyyy-MM-dd) of someone who is `years` old today plus `extraDays` days short of the next birthday. */
export function birthDateForAge(years: number, extraDays = 30): string {
  const d = new Date();
  d.setUTCFullYear(d.getUTCFullYear() - years);
  d.setUTCDate(d.getUTCDate() - extraDays);
  return d.toISOString().slice(0, 10);
}
