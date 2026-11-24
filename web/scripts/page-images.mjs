// Generates the optimized page banner / hero background images into web/public/images/ from the originals.
//
//   node scripts/page-images.mjs "<dir with the originals>" ["<Liga logo png>"] [outDir]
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
  liga: 'FondoTituloLigaAMSFondo.png',
};
const WIDTHS = [640, 1280, 1920];

async function emit(name, input) {
  const meta = await sharp(input).metadata();
  const widths = WIDTHS.filter((w) => w <= (meta.width ?? 0));
  if (widths.length === 0) widths.push(meta.width);
  for (const width of widths) {
    const base = sharp(input).rotate().resize({ width, withoutEnlargement: true });
    // No .withMetadata(): sharp drops EXIF, ICC and XMP by default.
    await base
      .clone()
      .webp({ quality: 70, effort: 5 })
      .toFile(path.join(out, `${name}-${width}.webp`));
    await base
      .clone()
      .flatten({ background: '#0f2328' })
      .jpeg({ quality: 70, mozjpeg: true })
      .toFile(path.join(out, `${name}-${width}.jpg`));
    console.log('wrote', `${name}-${width}.webp/.jpg`);
  }
}

for (const [name, file] of Object.entries(IMAGES)) {
  const input = path.join(sourceArg, file);
  if (name === 'liga' && logoArg) {
    // League background with the league logo centred (for the phase 2 Liga page).
    const bg = await sharp(input).rotate().png().toBuffer();
    const { width, height } = await sharp(bg).metadata();
    const logo = await sharp(logoArg)
      .resize({ height: Math.round(height * 0.86), fit: 'inside' })
      .toBuffer();
    const composed = await sharp(bg)
      .composite([{ input: logo, gravity: 'centre' }])
      .png()
      .toBuffer();
    console.log('liga composite', width, 'x', height);
    await emit(name, composed);
  } else {
    await emit(name, input);
  }
}
