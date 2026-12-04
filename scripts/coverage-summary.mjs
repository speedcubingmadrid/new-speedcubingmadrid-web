// Summarises coverage output. Usage:
//   node scripts/coverage-summary.mjs dotnet <results-dir>   (Cobertura files from coverlet)
//   node scripts/coverage-summary.mjs vitest <coverage-summary.json>
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join } from 'node:path';

const BS = String.fromCharCode(92); // backslash (Windows paths)
const [mode, target] = process.argv.slice(2);
const pct = (c, t) => (t === 0 ? '  n/a' : `${((100 * c) / t).toFixed(1).padStart(5)}%`);
const row = (name, c, t) => console.log(`${name.padEnd(46)} ${pct(c, t)}  (${c}/${t} lines)`);

function walk(dir) {
  return readdirSync(dir).flatMap((n) => {
    const p = join(dir, n);
    return statSync(p).isDirectory() ? walk(p) : [p];
  });
}

if (mode === 'dotnet') {
  // Merge by line: the same source line can be hit by several test projects.
  const lines = new Map(); // "file:line" -> { hit, assembly, folder }
  for (const f of walk(target).filter((p) => p.endsWith('coverage.cobertura.xml'))) {
    const xml = readFileSync(f, 'utf8');
    for (const m of xml.matchAll(/<package name="([^"]+)"[\s\S]*?<\/package>/g)) {
      const assembly = m[1];
      for (const c of m[0].matchAll(/<class [^>]*filename="([^"]+)"[\s\S]*?<\/class>/g)) {
        const file = c[1].replaceAll(BS, '/');
        for (const l of c[0].matchAll(/<line number="(\d+)" hits="(\d+)"/g)) {
          const key = `${file}:${l[1]}`;
          const prev = lines.get(key);
          const hit = Number(l[2]) > 0 || prev?.hit === true;
          lines.set(key, { hit, assembly, file });
        }
      }
    }
  }
  const agg = (keyFn) => {
    const m = new Map();
    for (const v of lines.values()) {
      const k = keyFn(v);
      if (!k) continue;
      const a = m.get(k) ?? [0, 0];
      a[1]++;
      if (v.hit) a[0]++;
      m.set(k, a);
    }
    return [...m.entries()].sort();
  };
  console.log('== Per assembly (all test projects merged)');
  for (const [k, [c, t]] of agg((v) => v.assembly)) row(k, c, t);
  console.log('\n== Domain / Application folders (target >= 70 %)');
  const folder = (v) => {
    // Cobertura paths are relative to src/, e.g. "Ams.Identity\Domain\Foo.cs" (already normalised to "/").
    const parts = v.file.split('/');
    const root = parts.findIndex((p) => p.startsWith('Ams.'));
    const layer = root < 0 ? undefined : parts.slice(root + 1, -1).find((p) => p === 'Domain' || p === 'Application');
    return layer ? `${parts[root]}/${layer}` : null;
  };
  for (const [k, [c, t]] of agg(folder)) row(k, c, t);
  const all = [...lines.values()];
  console.log('');
  row('TOTAL', all.filter((v) => v.hit).length, all.length);
} else if (mode === 'vitest') {
  const s = JSON.parse(readFileSync(target, 'utf8'));
  const by = new Map();
  for (const [f, v] of Object.entries(s)) {
    if (f === 'total') continue;
    const rel = f.replaceAll(BS, '/').split('/src/')[1] ?? f;
    const k = rel.split('/').slice(0, -1).join('/') || '.';
    const a = by.get(k) ?? [0, 0];
    a[0] += v.lines.covered;
    a[1] += v.lines.total;
    by.set(k, a);
  }
  for (const [k, [c, t]] of [...by.entries()].sort()) row(k, c, t);
  row('TOTAL', s.total.lines.covered, s.total.lines.total);
} else {
  console.error('usage: coverage-summary.mjs dotnet <dir> | vitest <json>');
  process.exit(2);
}
