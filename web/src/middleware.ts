import { defineMiddleware } from 'astro:middleware';
import {
  cacheGet,
  cachePurge,
  cacheSet,
  isCacheableRequest,
  isPersonalPath,
  isPurgeAuthorized,
} from './lib/cache';

const PURGE_PATH = '/_internal/cache/purge';

export const onRequest = defineMiddleware(async (context, next) => {
  const { request } = context;
  const path = context.url.pathname;

  if (path === PURGE_PATH) {
    if (request.method !== 'POST') return new Response(null, { status: 405 });
    // Disabled (404) when CACHE_PURGE_SECRET is not configured.
    const secret = process.env.CACHE_PURGE_SECRET;
    if (!secret) return new Response(null, { status: 404 });
    if (!isPurgeAuthorized(secret, request.headers.get('authorization'))) {
      return new Response(null, { status: 401 });
    }
    return Response.json({ purged: cachePurge() });
  }

  // Personal pages: never shared, never stored (by us or by any intermediary).
  if (isPersonalPath(path)) {
    const response = await next();
    response.headers.set('cache-control', 'private, no-store');
    return response;
  }

  const key = path;
  // Requests with a query string are never cached: the key is the path only, so caching them would serve the
  // wrong variant (e.g. /blog?categoria=x) and let arbitrary query strings fill the cache.
  const cacheable =
    context.url.search === '' &&
    isCacheableRequest(request.method, path, request.headers.has('cookie'));
  if (!cacheable) return next();

  const hit = cacheGet(key);
  if (hit) {
    const headers = new Headers(hit.headers);
    headers.set('x-cache', 'HIT');
    return new Response(hit.body.slice(0), { status: hit.status, headers });
  }

  const response = await next();
  const contentType = response.headers.get('content-type') ?? '';
  if (
    response.status === 200 &&
    contentType.includes('text/html') &&
    !response.headers.has('set-cookie')
  ) {
    const body = await response.arrayBuffer();
    const headers = [...response.headers.entries()];
    cacheSet(key, { status: 200, headers, body });
    const out = new Headers(response.headers);
    out.set('x-cache', 'MISS');
    return new Response(body, { status: 200, headers: out });
  }
  return response;
});
