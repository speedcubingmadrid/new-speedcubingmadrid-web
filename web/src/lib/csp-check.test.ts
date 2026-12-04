import { describe, expect, it } from 'vitest';
import { cspProblems, directive, inlineBlocks, sha256Source } from './csp-check';

const base = "object-src 'none'; frame-ancestors 'none'; base-uri 'self'";

function policyFor(script: string, style: string): string {
  return `default-src 'self'; ${base}; script-src 'self' ${sha256Source(script)}; style-src 'self' ${sha256Source(style)}`;
}

describe('inlineBlocks', () => {
  it('finds inline scripts and styles but not external scripts', () => {
    const html =
      '<style>a{}</style><script src="/x.js"></script><script type="module">let a = 1;</script>';
    expect(inlineBlocks(html)).toEqual([
      { kind: 'style', content: 'a{}' },
      { kind: 'script', content: 'let a = 1;' },
    ]);
  });

  it('skips non-executable data blocks such as JSON-LD', () => {
    const html =
      '<script type="application/ld+json">{"@type":"Organization"}</script><script type="text/javascript">a()</script><script>b()</script>';
    expect(inlineBlocks(html)).toEqual([
      { kind: 'script', content: 'a()' },
      { kind: 'script', content: 'b()' },
    ]);
  });
});

describe('directive', () => {
  it('reads one directive', () => {
    expect(directive("a 'self'; b x y", 'b')).toBe('x y');
    expect(directive("a 'self'", 'c')).toBeUndefined();
  });
});

describe('cspProblems', () => {
  const script = 'console.log(1)';
  const style = 'body{margin:0}';
  const html = `<html><style>${style}</style><script>${script}</script></html>`;

  it('accepts a page whose inline blocks are all hashed', () => {
    expect(cspProblems(html, policyFor(script, style))).toEqual([]);
  });

  it('reports a missing header', () => {
    expect(cspProblems(html, null)).toEqual(['no Content-Security-Policy header']);
  });

  it('reports an inline script without its hash', () => {
    const tampered = html.replace('console.log(1)', 'alert(1)');
    expect(cspProblems(tampered, policyFor(script, style)).join('\n')).toContain(
      'inline script without a matching hash',
    );
  });

  it('reports unsafe-inline, style attributes and inline handlers', () => {
    const unsafe = `${base}; script-src 'self' 'unsafe-inline'; style-src 'self'`;
    expect(cspProblems('<p>x</p>', unsafe).join('\n')).toContain(
      'script-src allows unsafe sources',
    );
    expect(
      cspProblems('<p style="color:red">x</p>', policyFor(script, style)).join('\n'),
    ).toContain('style attribute');
    expect(cspProblems('<a onclick="x()">x</a>', policyFor(script, style)).join('\n')).toContain(
      'inline event handler',
    );
  });

  it('requires the framing and plugin directives', () => {
    const weak = `script-src 'self'; style-src 'self'`;
    expect(cspProblems('', weak)).toEqual([
      "missing object-src 'none'",
      "missing frame-ancestors 'none'",
      "missing base-uri 'self'",
    ]);
  });
});
