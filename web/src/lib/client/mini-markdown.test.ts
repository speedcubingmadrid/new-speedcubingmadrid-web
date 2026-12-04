import { describe, expect, it } from 'vitest';
import { isSafeHref, parseInline, parseMarkdown } from './mini-markdown';

describe('mini markdown', () => {
  it('parses headings, paragraphs and lists', () => {
    const blocks = parseMarkdown('# Título\n\nHola **mundo**\ncontinúa.\n\n- uno\n- dos\n');
    expect(blocks.map((b) => b.kind)).toEqual(['heading', 'paragraph', 'list']);
    expect(blocks[0]).toMatchObject({ kind: 'heading', level: 3 });
    expect(blocks[2]).toMatchObject({ kind: 'list' });
    expect((blocks[2] as { items: unknown[] }).items).toHaveLength(2);
  });

  it('keeps raw HTML as plain text', () => {
    const inlines = parseInline('<img src=x onerror=alert(1)> hola');
    expect(inlines).toEqual([{ kind: 'text', text: '<img src=x onerror=alert(1)> hola' }]);
  });

  it('only allows http(s) and site-relative links', () => {
    expect(isSafeHref('https://a.es')).toBe(true);
    expect(isSafeHref('/legal/privacidad')).toBe(true);
    expect(isSafeHref('//evil.com')).toBe(false);
    expect(isSafeHref('javascript:alert(1)')).toBe(false);
    expect(parseInline('[x](javascript:alert(1))').some((i) => i.kind === 'link')).toBe(false);
    expect(parseInline('[x](/ok)')).toEqual([{ kind: 'link', text: 'x', href: '/ok' }]);
  });

  it('handles emphasis and empty input', () => {
    expect(parseInline('a *b* c')).toHaveLength(3);
    expect(parseMarkdown('')).toEqual([]);
  });
});
