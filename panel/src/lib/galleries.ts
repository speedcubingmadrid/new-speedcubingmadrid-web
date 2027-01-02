/** Moves the item at `index` one place (`-1` earlier, `1` later); returns the ids in the new order. */
export function moved(ids: readonly string[], index: number, step: -1 | 1): string[] {
  const target = index + step;
  const next = [...ids];
  const a = next[index];
  const b = next[target];
  if (a === undefined || b === undefined) return next;
  next[index] = b;
  next[target] = a;
  return next;
}

/** "12 fotos (2 ocultas)". */
export function photosText(photos: number, hidden: number): string {
  const main = photos === 1 ? "1 foto" : `${photos} fotos`;
  return hidden > 0 ? `${main} (${hidden} ${hidden === 1 ? "oculta" : "ocultas"})` : main;
}
