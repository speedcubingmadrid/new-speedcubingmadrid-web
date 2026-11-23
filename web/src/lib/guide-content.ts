import { existsSync } from 'node:fs';
import { readFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { z } from 'zod';
import { resolveContentDir } from './content';
import { splitFrontmatter } from './frontmatter';
import { parseGuide, type ParsedGuide } from './guide';

const GuideMeta = z.object({
  title: z.string().min(1).default('Guía para padres y madres'),
  description: z.string().default(''),
  /** Shows the visible "texto provisional" banner. Set to false (or remove) with the real text. */
  placeholder: z.boolean().default(false),
  /** Public path of the PDF; the link is only shown when the file exists in web/public. */
  pdf: z
    .string()
    .regex(/^\/[A-Za-z0-9._/-]+\.pdf$/)
    .optional(),
});

export interface GuideDocument extends ParsedGuide {
  title: string;
  description: string;
  placeholder: boolean;
  pdf?: string | undefined;
}

export async function loadGuide(): Promise<GuideDocument> {
  const file = path.join(resolveContentDir(), 'guia-padres.md');
  const { data, body } = splitFrontmatter(await readFile(file, 'utf8'));
  const meta = GuideMeta.parse(data);
  return { ...meta, ...parseGuide(body) };
}

/** True when `/<publicPath>` is served as a static file (dist/client in the build, public/ in dev). */
export function publicFileExists(publicPath: string): boolean {
  if (!/^\/[A-Za-z0-9._/-]+$/.test(publicPath) || publicPath.includes('..')) return false;
  const rel = publicPath.slice(1);
  const here = path.dirname(fileURLToPath(import.meta.url));
  const roots = [
    path.resolve(process.cwd(), 'dist/client'),
    path.resolve(process.cwd(), 'public'),
    path.resolve(here, '../../client'),
    path.resolve(here, '../../../public'),
  ];
  return roots.some((root) => existsSync(path.join(root, rel)));
}
