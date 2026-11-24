import { existsSync } from 'node:fs';
import { readFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { Page } from '../blocks/schemas';

const SLUG = /^[a-z0-9]+(-[a-z0-9]+)*$/;

/**
 * Locates the repo `content/` directory.
 * Order: CONTENT_DIR env, ../content (dev, cwd = web/), ./content (Docker image if copied),
 * then relative to this module (src/lib in dev, dist/server/chunks in the build).
 */
export function resolveContentDir(): string {
  const here = path.dirname(fileURLToPath(import.meta.url));
  const candidates = [
    process.env.CONTENT_DIR,
    path.resolve(process.cwd(), '../content'),
    path.resolve(process.cwd(), 'content'),
    path.resolve(here, '../../../content'),
    path.resolve(here, '../../../../content'),
  ].filter((c): c is string => Boolean(c));
  const found = candidates.find((c) => existsSync(path.join(c, 'pages')));
  if (!found) throw new Error(`content/pages not found (tried: ${candidates.join(', ')})`);
  return found;
}

/** Loads and validates content/pages/<slug>.json. Returns null if the page does not exist. */
export async function getPage(slug: string): Promise<Page | null> {
  if (!SLUG.test(slug)) return null;
  const file = path.join(resolveContentDir(), 'pages', `${slug}.json`);
  let raw: string;
  try {
    raw = await readFile(file, 'utf8');
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code === 'ENOENT') return null;
    throw error;
  }
  const parsed = Page.safeParse(JSON.parse(raw));
  if (!parsed.success) {
    throw new Error(`Invalid page ${slug}.json: ${parsed.error.message}`);
  }
  return parsed.data;
}
