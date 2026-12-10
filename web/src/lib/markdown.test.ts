import { describe, expect, it } from 'vitest';
import { renderMarkdown } from './markdown';

describe('renderMarkdown', () => {
  it('renders basic markdown', () => {
    expect(renderMarkdown('**hola**')).toContain('<strong>hola</strong>');
  });

  it('strips script tags', () => {
    const html = renderMarkdown('hola <script>alert(1)</script>');
    expect(html).not.toContain('<script');
    expect(html).not.toContain('alert(1)');
  });

  it('strips event handler attributes', () => {
    const html = renderMarkdown('<img src="https://x.example/a.png" onerror="alert(1)">');
    expect(html).not.toContain('onerror');
  });

  it('removes javascript: links', () => {
    expect(renderMarkdown('[x](javascript:alert(1))')).not.toContain('javascript:');
  });

  it('adds rel to external links', () => {
    expect(renderMarkdown('[x](https://example.org)')).toContain('rel="noopener noreferrer"');
  });
});

describe('renderMarkdown images', () => {
  it('keeps internal images and drops external ones (CSP img-src self)', () => {
    expect(renderMarkdown('![a](/media/a.webp)')).toContain('src="/media/a.webp"');
    const external = renderMarkdown('![a](https://cdn.example/a.png)');
    expect(external).not.toContain('cdn.example');
  });
});
