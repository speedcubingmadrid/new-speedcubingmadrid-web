import { describe, expect, it } from 'vitest';
import {
  buildRss,
  filterByCategory,
  formatDateEs,
  parsePost,
  readingMinutes,
  sortPosts,
  toRssItems,
  validatePosts,
  visibleCategories,
  xmlEscape,
  type BlogCategory,
  type Post,
} from './blog';

const categories: BlogCategory[] = [
  { slug: 'tutoriales', name: 'Tutoriales' },
  { slug: 'eventos', name: 'Eventos' },
];

const file = (over: Record<string, string> = {}) => {
  const fields: Record<string, string> = {
    title: '"Hola & adiós"',
    slug: 'hola',
    date: '"2026-01-05"',
    category: 'tutoriales',
    excerpt: '"Resumen"',
    ...over,
  };
  const yaml = Object.entries(fields)
    .map(([k, v]) => `${k}: ${v}`)
    .join('\n');
  return `---\n${yaml}\n---\n\nCuerpo`;
};

const post = (
  slug: string,
  date: string,
  category = 'tutoriales',
  extra: Partial<Post> = {},
): Post => ({
  ...parsePost(`${slug}.md`, file({ slug, date: `"${date}"`, title: `"T ${slug}"`, category })),
  ...extra,
});

describe('parsePost', () => {
  it('applies defaults', () => {
    const p = parsePost('a.md', file());
    expect(p).toMatchObject({
      draft: false,
      placeholder: false,
      coverWidth: 1200,
      coverHeight: 630,
    });
    expect(p.body.trim()).toBe('Cuerpo');
  });
  it('rejects missing fields, bad slugs, bad dates and bad covers', () => {
    expect(() => parsePost('a.md', file({ excerpt: '""' }))).toThrow(/Invalid blog post a.md/);
    expect(() => parsePost('a.md', file({ slug: 'Hola Mundo' }))).toThrow();
    expect(() => parsePost('a.md', file({ date: '"2026-13-45"' }))).toThrow();
    expect(() => parsePost('a.md', file({ cover: '/img/x.png' }))).toThrow();
    expect(parsePost('a.md', file({ cover: '/blog/x.webp' })).cover).toBe('/blog/x.webp');
  });
  it('rejects slugs reserved by static routes', () => {
    expect(() => parsePost('a.md', file({ slug: 'categoria' }))).toThrow();
    expect(() => parsePost('a.md', file({ slug: 'rss' }))).toThrow();
  });
});

describe('validatePosts', () => {
  it('drops drafts', () => {
    const posts = [post('a', '2026-01-01'), post('b', '2026-01-02', 'tutoriales', { draft: true })];
    expect(validatePosts(posts, categories).map((p) => p.slug)).toEqual(['a']);
  });
  it('rejects duplicate slugs and unknown categories', () => {
    expect(() =>
      validatePosts([post('a', '2026-01-01'), post('a', '2026-01-02')], categories),
    ).toThrow(/Duplicate/);
    expect(() => validatePosts([post('a', '2026-01-01', 'otra')], categories)).toThrow(
      /unknown category/,
    );
  });
});

describe('sorting and filtering', () => {
  const posts = [
    post('a', '2026-01-01'),
    post('b', '2026-03-01', 'eventos'),
    post('c', '2026-02-01'),
    post('d', '2026-03-01'),
  ];
  it('sorts newest first, ties by title', () => {
    expect(sortPosts(posts).map((p) => p.slug)).toEqual(['b', 'd', 'c', 'a']);
  });
  it('does not mutate the input', () => {
    sortPosts(posts);
    expect(posts[0]?.slug).toBe('a');
  });
  it('filters by category', () => {
    expect(filterByCategory(posts, 'eventos').map((p) => p.slug)).toEqual(['b']);
    expect(filterByCategory(posts, 'nope')).toEqual([]);
  });
  it('hides empty categories and counts the rest', () => {
    expect(
      visibleCategories(
        categories,
        posts.filter((p) => p.category === 'tutoriales'),
      ),
    ).toEqual([{ slug: 'tutoriales', name: 'Tutoriales', count: 3 }]);
    expect(visibleCategories(categories, [])).toEqual([]);
  });
});

describe('dates and reading time', () => {
  it('formats dates in Spanish regardless of timezone', () => {
    expect(formatDateEs('2026-01-05')).toBe('5 de enero de 2026');
    expect(formatDateEs('2025-12-31')).toBe('31 de diciembre de 2025');
  });
  it('estimates at least one minute', () => {
    expect(readingMinutes('')).toBe(1);
    expect(readingMinutes('palabra '.repeat(450))).toBe(3);
  });
});

describe('RSS', () => {
  const posts = [post('a', '2026-01-01'), post('b', '2026-02-01', 'eventos')];
  it('maps posts to absolute, newest-first items with the category name', () => {
    const items = toRssItems(posts, categories, 'https://example.org');
    expect(items.map((i) => i.link)).toEqual([
      'https://example.org/blog/b',
      'https://example.org/blog/a',
    ]);
    expect(items[0]).toMatchObject({
      category: 'Eventos',
      pubDate: 'Sun, 01 Feb 2026 00:00:00 GMT',
      description: 'Resumen',
    });
  });
  it('honours the limit', () => {
    expect(toRssItems(posts, categories, 'https://example.org', 1)).toHaveLength(1);
  });
  it('escapes XML and builds a well-formed channel', () => {
    expect(xmlEscape(`<a href="x">&'</a>`)).toBe(
      '&lt;a href=&quot;x&quot;&gt;&amp;&apos;&lt;/a&gt;',
    );
    const xml = buildRss(toRssItems(posts, categories, 'https://example.org'), {
      title: 'Blog & más',
      description: 'd',
      site: 'https://example.org',
    });
    expect(xml.startsWith('<?xml')).toBe(true);
    expect(xml).toContain('<title>Blog &amp; más</title>');
    expect(xml).toContain('href="https://example.org/blog/rss.xml"');
    expect(xml.match(/<item>/g)).toHaveLength(2);
  });
  it('builds a valid empty feed', () => {
    const xml = buildRss([], { title: 't', description: 'd', site: 'https://example.org' });
    expect(xml).not.toContain('<item>');
    expect(xml).toContain('</channel>');
  });
});
