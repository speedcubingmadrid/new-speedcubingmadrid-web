import { readdirSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { describe, expect, it } from 'vitest';
import { Page } from '../blocks/schemas';
import { resolveContentDir } from './content';

const dir = path.join(resolveContentDir(), 'pages');
const files = readdirSync(dir).filter((f) => f.endsWith('.json'));

describe('content/pages', () => {
  it('has the M1.4 pages', () => {
    for (const slug of [
      'inicio',
      'speedcubing',
      'documentos',
      'legal-aviso-legal',
      'legal-privacidad',
      'legal-datos-socios',
      'legal-cookies',
      'legal-condiciones-cuota',
    ]) {
      expect(files).toContain(`${slug}.json`);
    }
  });
  it.each(files)('%s is valid and matches its file name', (file) => {
    const page = Page.parse(JSON.parse(readFileSync(path.join(dir, file), 'utf8')));
    expect(`${page.slug}.json`).toBe(file);
  });
  it.each(files.filter((f) => f.startsWith('legal-')))(
    '%s is marked as a legal draft (U-11)',
    (file) => {
      const page = Page.parse(JSON.parse(readFileSync(path.join(dir, file), 'utf8')));
      expect(page.blocks.some((b) => b.type === 'notice' && b.kind === 'draft')).toBe(true);
    },
  );
  it.each(files)(
    '%s shows the placeholder notice whenever it still has provisional or example text',
    (file) => {
      const raw = readFileSync(path.join(dir, file), 'utf8');
      const page = Page.parse(JSON.parse(raw));
      const hasNotice = page.blocks.some((b) => b.type === 'notice');
      if (/provisional|ejemplo/i.test(raw)) expect(hasNotice, file).toBe(true);
    },
  );
  it('the brand pages use the old site copy, without the placeholder notice where it is final', () => {
    const inicio = Page.parse(JSON.parse(readFileSync(path.join(dir, 'inicio.json'), 'utf8')));
    expect(inicio.blocks.some((b) => b.type === 'notice')).toBe(false);
    expect(JSON.stringify(inicio)).not.toContain('speedcubingmadrid.org');
  });
});
