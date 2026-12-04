import type { APIRoute } from 'astro';
import { loadBlog } from '../../lib/blog-content';
import { buildRss, toRssItems } from '../../lib/blog';

export const GET: APIRoute = async ({ site }) => {
  const base = site?.toString() ?? 'http://localhost:4321';
  const { posts, categories } = await loadBlog();
  const xml = buildRss(toRssItems(posts, categories, base), {
    title: 'Blog - Speedcubing Madrid',
    description: 'Noticias, tutoriales y crónicas de la Asociación Madrileña de Speedcubing.',
    site: base,
  });
  return new Response(xml, {
    headers: {
      'content-type': 'application/rss+xml; charset=utf-8',
      'cache-control': 'public, max-age=600',
    },
  });
};
