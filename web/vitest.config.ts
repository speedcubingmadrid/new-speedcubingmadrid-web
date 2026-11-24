import { defineConfig } from 'vitest/config';

export default defineConfig({
  test: {
    include: ['src/**/*.test.ts'],
    // `npm run coverage` (see scripts/coverage.sh). Unit tests target logic, so .astro/.tsx UI is mostly uncovered by design.
    coverage: {
      provider: 'v8',
      reporter: ['text-summary', 'json-summary'],
      include: ['src/**/*.{ts,tsx}'],
      exclude: ['**/*.test.ts'],
    },
  },
});
