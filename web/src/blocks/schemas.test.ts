import { describe, expect, it } from 'vitest';
import { Block, Page } from './schemas';

const img = { src: '/img/a.png', alt: 'a' };
const link = { label: 'Ir', href: '/x' };

const valid: Record<string, unknown> = {
  hero: { type: 'hero', title: 'T', cta: link, image: img },
  textImage: { type: 'textImage', title: 'T', markdown: 'hola' },
  cards: { type: 'cards', items: [{ title: 'A', href: '/a' }] },
  team: { type: 'team', members: [{ name: 'N', role: 'R', wcaId: '2015ABCD01' }] },
  faq: { type: 'faq', items: [{ question: 'Q', answerMarkdown: 'A' }] },
  sponsors: { type: 'sponsors', items: [{ name: 'WCA', href: 'https://example.org' }] },
  cta: { type: 'cta', title: 'T', primary: link },
  documentList: { type: 'documentList', items: [{ title: 'Estatutos', href: '/docs/e.pdf' }] },
  competitionList: { type: 'competitionList', items: [{ name: 'C', date: '2027-01-31' }] },
  richText: { type: 'richText', markdown: '# hola' },
  notice: { type: 'notice', kind: 'draft' },
};

const invalid: Record<string, unknown> = {
  hero: { type: 'hero', title: '' },
  textImage: { type: 'textImage', title: 'T' },
  cards: { type: 'cards', items: [] },
  team: { type: 'team', members: [{ name: 'N', role: 'R', wcaId: 'bad' }] },
  faq: { type: 'faq', items: [{ question: 'Q' }] },
  sponsors: { type: 'sponsors', items: [{ name: 'X', href: 'javascript:alert(1)' }] },
  cta: { type: 'cta', title: 'T', primary: { label: 'x', href: '//evil.example' } },
  documentList: { type: 'documentList', items: [{ title: 'D' }] },
  competitionList: { type: 'competitionList', items: [{ name: 'C', date: '31/01/2027' }] },
  richText: { type: 'richText', markdown: '' },
  notice: { type: 'notice', kind: 'other' },
};

describe('block schemas', () => {
  it.each(Object.keys(valid))('%s accepts a valid block', (type) => {
    expect(Block.safeParse(valid[type]).success).toBe(true);
  });

  it.each(Object.keys(invalid))('%s rejects an invalid block', (type) => {
    expect(Block.safeParse(invalid[type]).success).toBe(false);
  });

  it('rejects an unknown block type', () => {
    expect(Block.safeParse({ type: 'nope' }).success).toBe(false);
  });

  it('accepts the optional hidden flag', () => {
    expect(Block.safeParse({ ...(valid.richText as object), hidden: true }).success).toBe(true);
  });

  it('notice defaults to the placeholder kind', () => {
    expect(Block.parse({ type: 'notice' })).toMatchObject({ kind: 'placeholder' });
  });

  it('competitionList defaults to an empty list', () => {
    const parsed = Block.parse({ type: 'competitionList' });
    expect(parsed).toMatchObject({ items: [] });
  });
});

describe('page schema', () => {
  it('validates a page and rejects a bad slug', () => {
    const page = { slug: 'inicio', title: 'T', description: 'D', blocks: [valid.hero] };
    expect(Page.safeParse(page).success).toBe(true);
    expect(Page.safeParse({ ...page, slug: '../etc' }).success).toBe(false);
  });
});

describe('image src', () => {
  it('accepts internal paths only (CSP img-src self)', () => {
    const hero = (src: string) =>
      Block.safeParse({ type: 'hero', title: 'T', image: { src, alt: 'a' } }).success;
    expect(hero('/media/a.webp')).toBe(true);
    expect(hero('https://cdn.example/a.png')).toBe(false);
    expect(hero('//cdn.example/a.png')).toBe(false);
    expect(hero('data:image/png;base64,AAAA')).toBe(false);
  });
});
