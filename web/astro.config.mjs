import { defineConfig } from 'astro/config';
import node from '@astrojs/node';
import react from '@astrojs/react';
import { createHash } from 'node:crypto';
import { JS_CLASS_SCRIPT } from './src/lib/js-class.mjs';

const sha256 = (text) => `sha256-${createHash('sha256').update(text).digest('base64')}`;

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
        "img-src 'self' data:",
        "font-src 'self'",
        "connect-src 'self'",
        "object-src 'none'",
        "frame-ancestors 'none'",
        "base-uri 'self'",
        "form-action 'self'",
        "frame-src 'none'",
        "manifest-src 'self'",
      ],
      // The only is:inline script (Base.astro): Astro hashes bundled and processed scripts, not is:inline ones.
      scriptDirective: { hashes: [sha256(JS_CLASS_SCRIPT)] },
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
