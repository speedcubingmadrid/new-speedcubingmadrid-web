import type { APIRoute } from 'astro';
import { buildRobots } from '../lib/seo';

// PUBLIC_MODE is read at request time (like Base.astro) so one image serves staging and production.
export const GET: APIRoute = ({ site }) => {
  const staging = process.env.PUBLIC_MODE === 'staging';
  const body = buildRobots({ staging, site: site?.toString() ?? 'http://localhost:4321' });
  return new Response(body, {
    headers: {
      'content-type': 'text/plain; charset=utf-8',
      'cache-control': 'public, max-age=600',
    },
  });
};
