/** Names only allow letters, spaces, hyphens and apostrophes, so uniqueness comes from a letters-only token. */
export function alphaToken(length = 8): string {
  const letters = 'abcdefghijklmnopqrstuvwxyz';
  let out = '';
  for (let i = 0; i < length; i++) out += letters[Math.floor(Math.random() * letters.length)];
  return out;
}

export function capitalised(word: string): string {
  return word.charAt(0).toUpperCase() + word.slice(1);
}
