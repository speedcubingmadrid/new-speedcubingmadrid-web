// Generates the optimized partner-association logos shown in the footer into web/public/brand/partners/.
//
//   node scripts/partner-logos.mjs "<dir with AAS.png ACSC.png AES.png EC.png WCA.png>" [outDir]
//
// The originals (125x125 RGBA PNG) live in the git-ignored `initial-docs/asociaciones/` and are never committed;
// the generated files are. Transparency is kept; output is 128x128 (2x for a 64 css px tile), palette PNG.
// Details: docs/technical/web-frontend.md (Partner logos).
import { mkdir } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import sharp from 'sharp';

const [, , sourceArg, outArg] = process.argv;
if (!sourceArg) {
  console.error('Usage: node scripts/partner-logos.mjs <sourceDir> [outDir]');
  process.exit(1);
}
const here = path.dirname(fileURLToPath(import.meta.url));
const out = path.resolve(outArg ?? path.join(here, '..', 'public', 'brand', 'partners'));
await mkdir(out, { recursive: true });

// Source file -> published file (must match `friends[].logo` in src/lib/site.ts).
const PARTNERS = { AAS: 'aas', ACSC: 'acsc', AES: 'aes', EC: 'euskalcubing', WCA: 'wca' };
const SIZE = 128;
const CLEAR = { r: 0, g: 0, b: 0, alpha: 0 };
// Square logos reach the corners of their canvas, which touch the round white footer tile.
// Scale them down inside the canvas (transparent margin) so they sit fully inside the circle.
const SCALE = { AAS: 0.8 };

for (const [source, slug] of Object.entries(PARTNERS)) {
  const meta = await sharp(path.join(sourceArg, `${source}.png`)).metadata();
  if (!meta.hasAlpha) throw new Error(`${source}.png: expected an RGBA PNG`);
  const inner = Math.round(SIZE * (SCALE[source] ?? 1));
  const margin = Math.floor((SIZE - inner) / 2);
  await sharp(path.join(sourceArg, `${source}.png`))
    .resize({ width: inner, height: inner, fit: 'contain', background: CLEAR, kernel: 'lanczos3' })
    .extend({ top: margin, left: margin, bottom: SIZE - inner - margin, right: SIZE - inner - margin, background: CLEAR })
    .png({ compressionLevel: 9, palette: true, quality: 90 })
    .toFile(path.join(out, `${slug}.png`));
  console.log('wrote', `${slug}.png`);
}
