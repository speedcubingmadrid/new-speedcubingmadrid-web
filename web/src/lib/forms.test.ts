import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { describe, expect, it } from 'vitest';

// Every form must declare method="post": a form submitted before its island hydrates would otherwise be a GET and put
// the fields (email, password) in the URL, the browser history and the access log (ZAP 10024, 2026-12-10). The only
// exception is a public filter (no personal field, e.g. the Liga season and competition), marked `data-public-filter`.
function sourceFiles(dir: string): string[] {
  return readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) return sourceFiles(path);
    return /\.(tsx|astro)$/.test(entry.name) ? [path] : [];
  });
}

describe('forms', () => {
  it('declare method="post"', () => {
    const root = join(__dirname, '..');
    const offenders = sourceFiles(root).flatMap((file) =>
      [...readFileSync(file, 'utf8').matchAll(/<form\b[^>]*>/g)]
        .filter((m) => !/\bmethod="post"/.test(m[0]) && !/\bdata-public-filter\b/.test(m[0]))
        .map(() => file),
    );
    expect(offenders).toEqual([]);
  });
});
