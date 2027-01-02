import { CONTACT_EMAIL, LOGO_PATH, SITE_NAME, social, type Link } from './site';

// SEO helpers (pure): sitemap.xml, robots.txt and the Organization JSON-LD. The endpoints are thin wrappers.

function xmlEscape(value: string): string {
  return value
    .replace(/&/g, '&amp;')
    .replace(/</g, '&lt;')
    .replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;')
    .replace(/'/g, '&apos;');
}

export interface SitemapEntry {
  /** Path starting with `/`. */
  path: string;
  /** `YYYY-MM-DD`; only set where a real date exists (blog posts). */
  lastmod?: string;
}

/** Indexable static pages. Never add personal pages (see `PERSONAL_PREFIXES` in cache.ts) or `/admin`. */
export const STATIC_PATHS = [
  '/',
  '/speedcubing',
  '/eventos',
  '/socios',
  '/liga',
  '/liga/familiares',
  '/contacto',
  '/documentos',
  '/guia-padres',
  '/blog',
  '/legal/aviso-legal',
  '/legal/privacidad',
  '/legal/datos-socios',
  '/legal/cookies',
  '/legal/condiciones-cuota',
];

/** Static pages, then one entry per visible blog category, then posts (newest first, with `lastmod`). */
export function sitemapEntries(
  posts: { slug: string; date: string }[],
  categorySlugs: string[],
): SitemapEntry[] {
  return [
    ...STATIC_PATHS.map((path) => ({ path })),
    ...categorySlugs.map((slug) => ({ path: `/blog/categoria/${slug}` })),
    ...posts.map((p) => ({ path: `/blog/${p.slug}`, lastmod: p.date })),
  ];
}

export function buildSitemap(entries: SitemapEntry[], site: string): string {
  const urls = entries
    .map((e) => {
      const loc = xmlEscape(new URL(e.path, site).toString());
      const lastmod = e.lastmod ? `<lastmod>${xmlEscape(e.lastmod)}</lastmod>` : '';
      return `  <url><loc>${loc}</loc>${lastmod}</url>`;
    })
    .join('\n');
  return (
    `<?xml version="1.0" encoding="UTF-8"?>\n` +
    `<urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">\n` +
    (urls ? `${urls}\n` : '') +
    `</urlset>\n`
  );
}

/** Paths crawlers must not visit (personal, transactional or not public). */
export const DISALLOWED_PATHS = [
  '/admin/',
  '/api/',
  '/cuenta',
  '/area-socios/',
  '/galerias',
  '/hazte-socio',
  '/acceder',
  '/registro',
  '/recuperar',
  '/confirmar-correo',
  '/reactivar-cuenta',
  '/tutela',
  '/acceso-propio',
  '/cerrar-sesiones',
  '/_internal/',
];

export function buildRobots(options: { staging: boolean; site: string }): string {
  if (options.staging) return 'User-agent: *\nDisallow: /\n';
  const sitemap = new URL('/sitemap.xml', options.site).toString();
  return (
    'User-agent: *\n' +
    DISALLOWED_PATHS.map((p) => `Disallow: ${p}`).join('\n') +
    `\n\nSitemap: ${sitemap}\n`
  );
}

export function organizationJsonLd(site: string, links: Link[] = social): Record<string, unknown> {
  return {
    '@context': 'https://schema.org',
    '@type': 'Organization',
    name: SITE_NAME,
    url: new URL('/', site).toString(),
    logo: new URL(LOGO_PATH, site).toString(),
    email: CONTACT_EMAIL,
    sameAs: links.map((l) => l.href),
  };
}

/** Serialises JSON-LD safely for an inline `<script>`: `<` is escaped so the data can never close the tag. */
export function jsonLdScript(data: unknown): string {
  return JSON.stringify(data).replace(/</g, '\\u003c');
}
