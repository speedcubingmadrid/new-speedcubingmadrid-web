import { z } from 'zod';
import { splitFrontmatter } from './frontmatter';
import { renderMarkdown } from './markdown';

// Blog: pure helpers (frontmatter validation, sorting, category filtering, RSS). File access is in blog-content.ts.

/** Slugs that would collide with static routes under /blog. */
export const RESERVED_SLUGS = ['categoria', 'rss'];

const kebab = /^[a-z0-9]+(-[a-z0-9]+)*$/;
const isoDate = /^\d{4}-\d{2}-\d{2}$/;

export const BlogCategory = z.object({
  slug: z.string().regex(kebab),
  name: z.string().min(1),
  description: z.string().optional(),
});
export type BlogCategory = z.infer<typeof BlogCategory>;
export const BlogCategories = z.array(BlogCategory);

export const PostFrontmatter = z.object({
  title: z.string().min(1),
  slug: z
    .string()
    .regex(kebab)
    .refine((s) => !RESERVED_SLUGS.includes(s), 'reserved slug'),
  /** YYYY-MM-DD (quote it in YAML). */
  date: z
    .string()
    .regex(isoDate)
    .refine((d) => !Number.isNaN(Date.parse(`${d}T00:00:00Z`)), 'invalid date'),
  /** Category slug from content/blog/categories.json. */
  category: z.string().regex(kebab),
  excerpt: z.string().min(1),
  /** Optional cover: a WebP under web/public/blog/, referenced as `/blog/<file>.webp`. */
  cover: z
    .string()
    .regex(/^\/blog\/[A-Za-z0-9._-]+\.webp$/, 'cover must be /blog/<file>.webp')
    .optional(),
  coverAlt: z.string().default(''),
  coverWidth: z.number().int().positive().default(1200),
  coverHeight: z.number().int().positive().default(630),
  draft: z.boolean().default(false),
  /** Shows the visible "texto provisional" banner. Remove when the real post goes in. */
  placeholder: z.boolean().default(false),
});
export type PostFrontmatter = z.infer<typeof PostFrontmatter>;

export interface Post extends PostFrontmatter {
  body: string;
}

export function parsePost(fileName: string, raw: string): Post {
  try {
    const { data, body } = splitFrontmatter(raw);
    const parsed = PostFrontmatter.safeParse(data);
    if (!parsed.success) throw new Error(parsed.error.message);
    return { ...parsed.data, body };
  } catch (error) {
    throw new Error(`Invalid blog post ${fileName}: ${(error as Error).message}`, { cause: error });
  }
}

/** Rejects duplicate slugs and unknown categories, then drops drafts (they are never built). */
export function validatePosts(posts: Post[], categories: BlogCategory[]): Post[] {
  const known = new Set(categories.map((c) => c.slug));
  const seen = new Set<string>();
  for (const post of posts) {
    if (seen.has(post.slug)) throw new Error(`Duplicate blog slug: ${post.slug}`);
    seen.add(post.slug);
    if (!known.has(post.category)) {
      throw new Error(`Blog post ${post.slug} uses unknown category "${post.category}"`);
    }
  }
  return posts.filter((p) => !p.draft);
}

/** Newest first; same date falls back to title so the order is deterministic. */
export function sortPosts<T extends Pick<Post, 'date' | 'title'>>(posts: T[]): T[] {
  return [...posts].sort(
    (a, b) => b.date.localeCompare(a.date) || a.title.localeCompare(b.title, 'es'),
  );
}

export const filterByCategory = <T extends Pick<Post, 'category'>>(
  posts: T[],
  category: string,
): T[] => posts.filter((p) => p.category === category);

export interface CategoryWithCount extends BlogCategory {
  count: number;
}

/** Categories in config order with their post counts; empty categories are hidden. */
export function visibleCategories(
  categories: BlogCategory[],
  posts: Pick<Post, 'category'>[],
): CategoryWithCount[] {
  return categories
    .map((c) => ({ ...c, count: posts.filter((p) => p.category === c.slug).length }))
    .filter((c) => c.count > 0);
}

const WORDS_PER_MINUTE = 200;

export function readingMinutes(markdown: string): number {
  const words = markdown.split(/\s+/).filter(Boolean).length;
  return Math.max(1, Math.ceil(words / WORDS_PER_MINUTE));
}

const dateFormat = new Intl.DateTimeFormat('es-ES', {
  day: 'numeric',
  month: 'long',
  year: 'numeric',
  timeZone: 'UTC',
});

/** `2026-01-05` -> `5 de enero de 2026`. */
export function formatDateEs(isoDay: string): string {
  return dateFormat.format(new Date(`${isoDay}T00:00:00Z`));
}

export const postPath = (slug: string): string => `/blog/${slug}`;
export const categoryPath = (slug: string): string => `/blog/categoria/${slug}`;

export const renderPostBody = (post: Pick<Post, 'body'>): string => renderMarkdown(post.body);

// ---- RSS ----

export interface RssItem {
  title: string;
  link: string;
  guid: string;
  pubDate: string;
  description: string;
  category: string;
}

export function xmlEscape(text: string): string {
  return text
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&apos;');
}

export function toRssItems(
  posts: Post[],
  categories: BlogCategory[],
  site: string,
  limit = 20,
): RssItem[] {
  const names = new Map(categories.map((c) => [c.slug, c.name]));
  return sortPosts(posts)
    .slice(0, limit)
    .map((p) => {
      const link = new URL(postPath(p.slug), site).toString();
      return {
        title: p.title,
        link,
        guid: link,
        pubDate: new Date(`${p.date}T00:00:00Z`).toUTCString(),
        description: p.excerpt,
        category: names.get(p.category) ?? p.category,
      };
    });
}

export function buildRss(
  items: RssItem[],
  channel: { title: string; description: string; site: string },
): string {
  const self = new URL('/blog/rss.xml', channel.site).toString();
  const blogUrl = new URL('/blog', channel.site).toString();
  const body = items
    .map(
      (i) =>
        `    <item>\n` +
        `      <title>${xmlEscape(i.title)}</title>\n` +
        `      <link>${xmlEscape(i.link)}</link>\n` +
        `      <guid isPermaLink="true">${xmlEscape(i.guid)}</guid>\n` +
        `      <pubDate>${i.pubDate}</pubDate>\n` +
        `      <category>${xmlEscape(i.category)}</category>\n` +
        `      <description>${xmlEscape(i.description)}</description>\n` +
        `    </item>`,
    )
    .join('\n');
  return (
    `<?xml version="1.0" encoding="UTF-8"?>\n` +
    `<rss version="2.0" xmlns:atom="http://www.w3.org/2005/Atom">\n` +
    `  <channel>\n` +
    `    <title>${xmlEscape(channel.title)}</title>\n` +
    `    <link>${xmlEscape(blogUrl)}</link>\n` +
    `    <description>${xmlEscape(channel.description)}</description>\n` +
    `    <language>es</language>\n` +
    `    <atom:link href="${xmlEscape(self)}" rel="self" type="application/rss+xml" />\n` +
    (body ? `${body}\n` : '') +
    `  </channel>\n` +
    `</rss>\n`
  );
}
