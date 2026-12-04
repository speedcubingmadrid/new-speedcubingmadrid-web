import { defineConfig } from 'astro/config';
import node from '@astrojs/node';
import react from '@astrojs/react';

export default defineConfig({
  site: process.env.PUBLIC_SITE_URL ?? 'http://localhost:4321',
  output: 'server',
  adapter: node({ mode: 'standalone' }),
  integrations: [react()],
  trailingSlash: 'never',
  security: {
    checkOrigin: true,
    // Hash-based CSP (D-0xx): Astro hashes every bundled/inline script and style at build time and emits them in a
    // <meta http-equiv> tag, so pages stay cacheable by the micro-cache (a per-request nonce could not be). Caddy adds the
    // directives a meta tag cannot carry (frame-ancestors).
    csp: {
      algorithm: 'SHA-256',
      directives: [
        "default-src 'self'",
        "img-src 'self' data: https:",
        "font-src 'self'",
        "connect-src 'self'",
        "object-src 'none'",
        "frame-ancestors 'none'",
        "base-uri 'self'",
        "form-action 'self'",
        "frame-src 'none'",
        "manifest-src 'self'",
      ],
    },
  },
  vite: {
    // `astro dev` without Docker/Caddy: islands call the API same-origin at /api, so proxy it.
    server: {
      proxy: {
        '/api': {
          target: process.env.API_PROXY_TARGET ?? 'https://localhost',
          changeOrigin: true,
          secure: false,
        },
      },
    },
  },
  devToolbar: { enabled: false },
});
