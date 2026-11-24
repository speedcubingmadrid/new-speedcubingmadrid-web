// Generates the optimized brand derivatives in web/public/brand/ from the original AMS logo (RGBA PNG).
//
//   node scripts/brand-assets.mjs "<path to Logo AMS 2024 - Color-cropped.png>" [outDir]
//
// The original lives in the git-ignored `initial-docs/brand/` and is never committed; the generated files are.
// Output is deterministic for a given source and sharp version. Details: docs/technical/web-frontend.md (Brand).
import { mkdir, writeFile } from 'node:fs/promises';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import sharp from 'sharp';

const [, , sourceArg, outArg] = process.argv;
if (!sourceArg) {
  console.error('Usage: node scripts/brand-assets.mjs <logo.png> [outDir]');
  process.exit(1);
}
const here = path.dirname(fileURLToPath(import.meta.url));
const out = path.resolve(outArg ?? path.join(here, '..', 'public', 'brand'));
await mkdir(out, { recursive: true });

const source = sharp(sourceArg);
const meta = await source.metadata();
if (!meta.width || !meta.height || !meta.hasAlpha) {
  throw new Error('Expected an RGBA logo PNG');
}
const sourceBuffer = await source.png().toBuffer();
const WHITE = { r: 255, g: 255, b: 255, alpha: 1 };
const CLEAR = { r: 0, g: 0, b: 0, alpha: 0 };
// Sticker colours of the logo, left to right in the OG stripe (see tokens.css `--cube-*`).
const CUBE = ['#294b97', '#e0252a', '#3a9c46', '#ddda47', '#eda93b', '#eeeeec'];

// librsvg rasterizes SVG at 96 dpi by default (1.33x); force 72 so 1 SVG unit = 1 px.
const svg = (markup) => sharp(Buffer.from(markup), { density: 72 }).png().toBuffer();

const write = async (name, pipeline) => {
  await pipeline.toFile(path.join(out, name));
  console.log('wrote', name);
};

// 1. Header logo: displayed 52x56 css px; 1x and 2x. Palette PNG is smaller than WebP at these sizes, so no WebP.
for (const width of [104, 208]) {
  const resized = sharp(sourceBuffer).resize({ width, kernel: 'lanczos3' });
  await write(
    `logo-${width}.png`,
    resized.png({ compressionLevel: 9, palette: true, quality: 90 }),
  );
}
// Larger logo for structured data (Organization.logo) and sharing.
await write(
  'logo-512.png',
  sharp(sourceBuffer).resize({ width: 512 }).png({ compressionLevel: 9 }),
);

// 2. Map-only mark for small icons: the "AMS" lettering is erased (too detailed at 16-32 px), then the
// image is trimmed to the map and padded to a square.
const { width: W, height: H } = meta;
const eraseText = await svg(
  `<svg xmlns="http://www.w3.org/2000/svg" width="${W}" height="${H}">` +
    `<polygon points="0,1110 560,1110 690,1175 690,1330 655,1372 0,1372" fill="#000"/></svg>`,
);
// (sharp runs composite after trim, so erase first and trim in a second pipeline)
const erased = await sharp(sourceBuffer)
  .composite([{ input: eraseText, blend: 'dest-out' }])
  .png()
  .toBuffer();
const mapOnly = await sharp(erased).trim({ threshold: 1 }).png().toBuffer();

const square = async (size, { background = CLEAR, padding = 0.04 } = {}) => {
  const inner = Math.round(size * (1 - padding * 2));
  const mark = await sharp(mapOnly)
    .resize({ width: inner, height: inner, fit: 'contain', background: CLEAR })
    .toBuffer();
  return sharp({ create: { width: size, height: size, channels: 4, background } })
    .composite([{ input: mark, gravity: 'centre' }])
    .png({ compressionLevel: 9 });
};
await write('favicon-32.png', await square(32, { padding: 0.02 }));
await write('favicon-48.png', await square(48, { padding: 0.02 }));
await write('apple-touch-icon.png', await square(180, { background: WHITE, padding: 0.1 }));
await write('icon-192.png', await square(192, { background: WHITE, padding: 0.1 }));
await write('icon-512.png', await square(512, { background: WHITE, padding: 0.1 }));

// favicon.ico: 16, 32 and 48 px PNG frames in one ICO container.
const frames = [];
for (const size of [16, 32, 48]) {
  frames.push({ size, data: await (await square(size, { padding: 0.02 })).toBuffer() });
}
const header = Buffer.alloc(6 + 16 * frames.length);
header.writeUInt16LE(0, 0);
header.writeUInt16LE(1, 2);
header.writeUInt16LE(frames.length, 4);
let offset = header.length;
frames.forEach((f, i) => {
  const at = 6 + i * 16;
  header[at] = f.size;
  header[at + 1] = f.size;
  header.writeUInt16LE(1, at + 4); // planes
  header.writeUInt16LE(32, at + 6); // bits per pixel
  header.writeUInt32LE(f.data.length, at + 8);
  header.writeUInt32LE(offset, at + 12);
  offset += f.data.length;
});
await writeFile(
  path.join(out, 'favicon.ico'),
  Buffer.concat([header, ...frames.map((f) => f.data)]),
);
console.log('wrote favicon.ico');

// 3. Default Open Graph image 1200x630: logo centred on white with the six-sticker stripe at the bottom.
const OG_W = 1200;
const OG_H = 630;
const STRIPE = 18;
const logo = await sharp(sourceBuffer)
  .resize({ height: OG_H - STRIPE - 80, fit: 'inside' })
  .toBuffer();
const logoMeta = await sharp(logo).metadata();
const stripe = await svg(
  `<svg xmlns="http://www.w3.org/2000/svg" width="${OG_W}" height="${STRIPE}">` +
    CUBE.map(
      (c, i) =>
        `<rect x="${(OG_W / 6) * i}" width="${OG_W / 6 + 1}" height="${STRIPE}" fill="${c}"/>`,
    ).join('') +
    `</svg>`,
);
await write(
  'og-default.png',
  sharp({ create: { width: OG_W, height: OG_H, channels: 4, background: WHITE } })
    .composite([
      { input: logo, left: Math.round((OG_W - logoMeta.width) / 2), top: 40 },
      { input: stripe, left: 0, top: OG_H - STRIPE },
    ])
    .flatten({ background: WHITE })
    .png({ compressionLevel: 9 }),
);
