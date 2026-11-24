import { defineConfig } from 'vitest/config';
import react from '@vitejs/plugin-react';

// The panel lives under /admin/ (Caddy serves the build there, see docs/technical/admin-panel.md).
export default defineConfig({
  base: '/admin/',
  plugins: [react()],
  build: { outDir: 'dist', sourcemap: false, chunkSizeWarningLimit: 900 },
  server: {
    // `npm run dev` without Docker: /api is same-origin in production, so proxy it to the local stack.
    proxy: {
      '/api': {
        target: process.env.API_PROXY_TARGET ?? 'https://localhost',
        changeOrigin: true,
        secure: false,
      },
    },
  },
  test: {
    include: ['src/**/*.test.ts'],
    // `npm run coverage` (see scripts/coverage.sh).
    coverage: {
      provider: 'v8',
      reporter: ['text-summary', 'json-summary'],
      include: ['src/**/*.{ts,tsx}'],
      exclude: ['**/*.test.ts'],
    },
  },
});
