import { describe, expect, it } from 'vitest';
import {
  buildRobots,
  buildSitemap,
  jsonLdScript,
  organizationJsonLd,
  sitemapEntries,
  STATIC_PATHS,
} from './seo';
import { isPersonalPath } from './cache';
import { social } from './site';

const site = 'https://speedcubingmadrid.org';

describe('sitemap', () => {
  it('lists static pages, categories and posts with absolute URLs and lastmod for posts', () => {
    const xml = buildSitemap(
      sitemapEntries([{ slug: 'hola', date: '2026-11-01' }], ['noticias']),
      site,
    );
    expect(xml).toContain('<loc>https://speedcubingmadrid.org/</loc>');
    expect(xml).toContain('<loc>https://speedcubingmadrid.org/guia-padres</loc>');
    expect(xml).toContain('<loc>https://speedcubingmadrid.org/blog/categoria/noticias</loc>');
    expect(xml).toContain(
      '<loc>https://speedcubingmadrid.org/blog/hola</loc><lastmod>2026-11-01</lastmod>',
    );
    expect(xml.startsWith('<?xml')).toBe(true);
  });

  it('never includes personal or admin paths', () => {
    for (const p of STATIC_PATHS) {
      expect(isPersonalPath(p)).toBe(false);
      expect(p.startsWith('/admin')).toBe(false);
      expect(p).not.toBe('/cerrar-sesiones');
    }
  });

  it('escapes XML and uses the site host', () => {
    const xml = buildSitemap([{ path: '/a?b=1&c=2' }], 'https://x.test');
    expect(xml).toContain('https://x.test/a?b=1&amp;c=2');
  });

  it('is valid with no entries', () => {
    expect(buildSitemap([], site)).toContain('<urlset');
  });
});

describe('robots', () => {
  it('production allows everything except personal paths and points to the sitemap', () => {
    const txt = buildRobots({ staging: false, site });
    expect(txt).toContain('User-agent: *');
    for (const p of ['/admin/', '/api/', '/cuenta', '/area-socios/', '/galerias']) {
      expect(txt).toContain(`Disallow: ${p}\n`);
    }
    expect(txt).not.toContain('Disallow: /\n');
    expect(txt).toContain('Sitemap: https://speedcubingmadrid.org/sitemap.xml');
  });

  it('staging disallows everything and has no sitemap', () => {
    expect(buildRobots({ staging: true, site })).toBe('User-agent: *\nDisallow: /\n');
  });
});

describe('organization JSON-LD', () => {
  it('has name, url, email and the social links', () => {
    const ld = organizationJsonLd(site);
    expect(ld['@type']).toBe('Organization');
    expect(ld['name']).toBe('Asociación Madrileña de Speedcubing');
    expect(ld['url']).toBe('https://speedcubingmadrid.org/');
    expect(ld['logo']).toBe('https://speedcubingmadrid.org/brand/logo-512.png');
    expect(ld['email']).toBe('contacto@speedcubingmadrid.org');
    expect(ld['sameAs']).toEqual(social.map((s) => s.href));
  });

  it('escapes "<" so the data cannot close the script tag', () => {
    expect(jsonLdScript({ a: '</script><b>' })).not.toContain('<');
  });
});
