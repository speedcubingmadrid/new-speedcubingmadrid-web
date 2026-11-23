import { expect } from '@playwright/test';
import { MAILPIT_URL } from './env';

export interface MailSummary {
  ID: string;
  Subject: string;
  Created: string;
  To: { Address: string }[];
}

export interface Mail extends MailSummary {
  Text: string;
  HTML: string;
}

async function getJson<T>(path: string): Promise<T> {
  const res = await fetch(`${MAILPIT_URL}${path}`);
  if (!res.ok) throw new Error(`Mailpit ${path} answered ${res.status}`);
  return (await res.json()) as T;
}

/** All messages addressed to `to` (newest first). */
export async function mailsTo(to: string): Promise<MailSummary[]> {
  const result = await getJson<{ messages: MailSummary[] }>(
    `/api/v1/search?query=${encodeURIComponent(`to:"${to}"`)}&limit=50`,
  );
  return result.messages;
}

export async function readMail(id: string): Promise<Mail> {
  return getJson<Mail>(`/api/v1/message/${id}`);
}

/**
 * Waits (polling, no fixed sleep) until a mail to `to` whose subject contains `subject` exists and returns the
 * newest one. `minCount` > 1 waits for that many matching mails.
 */
export async function waitForMail(to: string, subject: string, minCount = 1): Promise<Mail> {
  let found: MailSummary[] = [];
  await expect
    .poll(
      async () => {
        found = (await mailsTo(to)).filter((m) => m.Subject.includes(subject));
        return found.length;
      },
      { message: `mail "${subject}" to ${to}`, timeout: 30_000, intervals: [250, 500, 1000] },
    )
    .toBeGreaterThanOrEqual(minCount);
  return readMail(found[0]!.ID);
}

/** Number of mails to `to` whose subject contains `subject`. */
export async function countMails(to: string, subject: string): Promise<number> {
  return (await mailsTo(to)).filter((m) => m.Subject.includes(subject)).length;
}

/** First https?:// link of the text body matching `pattern`. */
export function linkIn(mail: Mail, pattern: RegExp): string {
  const links = mail.Text.match(/https?:\/\/[^\s)>"]+/g) ?? [];
  const link = links.find((l) => pattern.test(l));
  if (!link) throw new Error(`No link matching ${pattern} in mail "${mail.Subject}":\n${mail.Text}`);
  return link;
}

/** Waits for a mail to `to` whose text body contains `needle` (e.g. a link path) and returns it. */
export async function waitForMailContaining(to: string, needle: string): Promise<Mail> {
  let found: Mail | undefined;
  await expect
    .poll(
      async () => {
        for (const summary of await mailsTo(to)) {
          const mail = await readMail(summary.ID);
          if (mail.Text.includes(needle)) {
            found = mail;
            return true;
          }
        }
        return false;
      },
      { message: `mail containing "${needle}" to ${to}`, timeout: 30_000, intervals: [250, 500, 1000] },
    )
    .toBe(true);
  return found!;
}
