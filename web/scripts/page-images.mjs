// Generates the optimized page banner / hero background images into web/public/images/ from the originals.
//
//   node scripts/page-images.mjs "<dir with the originals>" ["<Liga logo png>"] [outDir]
//   PAGE_IMAGES_ONLY=liga node scripts/page-images.mjs ...   (only that image)
//
// The originals live in the git-ignored `initial-docs/imagenes/` (and the league logo in `initial-docs/brand/`) and
// are never committed; the generated files are. For each image: WebP and JPEG (fallback) at 640 / 1280 / 1920 px
// wide (never upscaled), quality 70, EXIF/metadata stripped (the originals carry camera EXIF; the orientation is
// applied first). Output names: `<name>-<width>.webp|jpg`. They are decorative backgrounds (see Banner.astro and
// Hero.astro). Details: docs/technical/web-frontend.md (Page images).
import { mkdir } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import sharp from 'sharp';

const [, , sourceArg, logoArg, outArg] = process.argv;
if (!sourceArg) {
  console.error('Usage: node scripts/page-images.mjs <originalsDir> [ligaLogo.png] [outDir]');
  process.exit(1);
}
const here = path.dirname(fileURLToPath(import.meta.url));
const out = path.resolve(outArg ?? path.join(here, '..', 'public', 'images'));
await mkdir(out, { recursive: true });

// Output name -> original file.
const IMAGES = {
  home: 'INICIO-ams-people-scaled.jpeg',
  speedcubing: 'SPEEDCUBING-DSC0046-Mejorado-NR-1-scaled.jpg',
  contacto: 'CONTACTO-contacto-img-e1710501785681.jpg',
  blog: 'BLOG-fullsizeoutput_6ab.jpeg',
  eventos: 'EVENTOS-Eventos-cropped-scaled.jpg',
  liga: 'FondoTituloLigaAMSWeb-Alta.png',
};
const WIDTHS = [640, 1280, 1920];
// The Liga banner keeps the background's proportion, so on wide 2x screens it is drawn up to ~2900 px wide.
const LIGA_WIDTHS = [640, 1280, 1920, 2880];

// `crisp`: lossless WebP and 4:4:4 JPEG (no chroma subsampling), for flat colours with sharp edges (the Liga banner): the
// usual 4:2:0 subsampling blurs the red/blue edges.
async function emit(name, input, quality = 70, allWidths = WIDTHS, crisp = false) {
  const meta = await sharp(input).metadata();
  const widths = allWidths.filter((w) => w <= (meta.width ?? 0));
  if (widths.length === 0) widths.push(meta.width);
  for (const width of widths) {
    const base = sharp(input).rotate().resize({ width, withoutEnlargement: true });
    // No .withMetadata(): sharp drops EXIF, ICC and XMP by default.
    await base
      .clone()
      .webp(crisp ? { lossless: true, effort: 6 } : { quality, effort: 5 })
      .toFile(path.join(out, `${name}-${width}.webp`));
    await base
      .clone()
      .flatten({ background: '#0f2328' })
      .jpeg(crisp ? { quality: 92, chromaSubsampling: '4:4:4', mozjpeg: true } : { quality, mozjpeg: true })
      .toFile(path.join(out, `${name}-${width}.jpg`));
    console.log('wrote', `${name}-${width}.webp/.jpg`);
  }
}

// The league crest is a separate layer over the league background (built in the page, so it is never cropped): WebP and
// PNG (fallback), both keeping the transparency, trimmed of its transparent margin, 320 / 640 / 1016 px wide. The source
// can be the SVG (rendered at its own size, 1443 x 2048).
async function emitLogo(name, input) {
  const trimmed = await sharp(input).trim().toBuffer();
  for (const width of [320, 640, 1016]) {
    const base = sharp(trimmed).resize({ width, fit: 'inside', withoutEnlargement: true });
    await base.clone().webp({ lossless: true, effort: 6 }).toFile(path.join(out, `${name}-${width}.webp`));
    await base.clone().png({ compressionLevel: 9 }).toFile(path.join(out, `${name}-${width}.png`));
    console.log('wrote', `${name}-${width}.webp/.png`);
  }
}

// PAGE_IMAGES_ONLY=liga regenerates one image and leaves the other committed files untouched.
const only = process.env.PAGE_IMAGES_ONLY;
for (const [name, file] of Object.entries(IMAGES)) {
  if (only && name !== only) continue;
  const input = path.join(sourceArg, file);
  // The Liga background is a flat gradient with sharp triangles: lossless, never photo quality.
  await emit(name, input, 70, name === 'liga' ? LIGA_WIDTHS : WIDTHS, name === 'liga');
  if (name === 'liga' && logoArg) await emitLogo('liga-crest', logoArg);
}
