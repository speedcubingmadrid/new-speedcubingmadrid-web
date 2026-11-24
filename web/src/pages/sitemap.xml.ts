import type { APIRoute } from 'astro';
import { loadBlog } from '../lib/blog-content';
import { visibleCategories } from '../lib/blog';
import { buildSitemap, sitemapEntries } from '../lib/seo';

export const GET: APIRoute = async ({ site }) => {
  const base = site?.toString() ?? 'http://localhost:4321';
  const { posts, categories } = await loadBlog();
  const xml = buildSitemap(
    sitemapEntries(
      posts,
      visibleCategories(categories, posts).map((c) => c.slug),
    ),
    base,
  );
  return new Response(xml, {
    headers: {
      'content-type': 'application/xml; charset=utf-8',
      'cache-control': 'public, max-age=600',
    },
  });
};
