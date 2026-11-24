// Writes one JSON Schema per block to content/schemas/block-<type>.json (zod native export).
// Run with: npm run export:schemas
import { mkdirSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import { z } from 'zod';
import { blockSchemas, Page } from '../src/blocks/schemas.ts';

const outDir = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '../../content/schemas');
mkdirSync(outDir, { recursive: true });

const write = (name: string, schema: z.ZodType): void => {
  const json = z.toJSONSchema(schema, { io: 'input', target: 'draft-2020-12' });
  writeFileSync(path.join(outDir, name), `${JSON.stringify(json, null, 2)}\n`);
  console.log(`wrote ${name}`);
};

for (const [type, schema] of Object.entries(blockSchemas)) write(`block-${type}.json`, schema);
write('page.json', Page);
