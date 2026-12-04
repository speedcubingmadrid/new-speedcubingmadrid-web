import { writeFileSync } from 'node:fs';
import { join } from 'node:path';

/** Remembers when the run ended so the next one can let the server's rate-limit window expire first. */
export default function globalTeardown(): void {
  writeFileSync(join(import.meta.dirname, '.last-run'), String(Date.now()));
}
