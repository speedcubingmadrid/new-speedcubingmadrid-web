// Slug helpers shared by the blog and the parents' guide. Pure, unit tested.

const MAX_SLUG_LENGTH = 80;

/** Lower-case ASCII kebab-case: accents stripped, symbols dropped, length capped. */
export function slugify(text: string, fallback = 'seccion'): string {
  const base = text
    .normalize('NFD')
    .replace(/[̀-ͯ]/g, '')
    .toLowerCase()
    .replace(/&/g, ' y ')
    .replace(/[^a-z0-9]+/g, '-')
    .replace(/^-+|-+$/g, '')
    .slice(0, MAX_SLUG_LENGTH)
    .replace(/-+$/g, '');
  return base || fallback;
}

/** Returns `base`, or `base-2`, `base-3`... when taken; records the result in `used`. */
export function uniqueSlug(base: string, used: Set<string>): string {
  let candidate = base;
  let n = 2;
  while (used.has(candidate)) {
    candidate = `${base}-${n}`;
    n += 1;
  }
  used.add(candidate);
  return candidate;
}
