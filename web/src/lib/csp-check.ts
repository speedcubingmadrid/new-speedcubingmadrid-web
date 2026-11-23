// Checks that a rendered page satisfies its own Content-Security-Policy. The public site uses Astro's hash-based CSP
// (security.csp in astro.config.mjs): every inline <script>/<style> must have its SHA-256 in the header, and the policy
// must not fall back to 'unsafe-inline'. Pure functions, unit tested; scripts/verify-csp.ts runs them against a live server.
import { createHash } from 'node:crypto';

export interface InlineBlock {
  kind: 'script' | 'style';
  content: string;
}

/** True for a <script> `type` the browser executes (none, a JavaScript MIME type or `module`). */
function isExecutableScript(attrs: string): boolean {
  const type = /\stype\s*=\s*["']?([^"'\s>]*)/i.exec(attrs)?.[1]?.trim().toLowerCase();
  return !type || type === 'module' || /^(text|application)\/(x-)?(java|ecma)script$/.test(type);
}

/**
 * Inline (no `src`) <script> and <style> elements of an HTML document. Data blocks such as
 * `<script type="application/ld+json">` are skipped: they are never executed, so script-src does not apply.
 */
export function inlineBlocks(html: string): InlineBlock[] {
  const blocks: InlineBlock[] = [];
  for (const m of html.matchAll(/<(script|style)((?:\s[^>]*)?)>([\s\S]*?)<\/\1>/gi)) {
    const tag = m[1]?.toLowerCase() as 'script' | 'style';
    const attrs = m[2] ?? '';
    if (tag === 'script' && (/\ssrc\s*=/i.test(attrs) || !isExecutableScript(attrs))) continue;
    blocks.push({ kind: tag, content: m[3] ?? '' });
  }
  return blocks;
}

export function sha256Source(content: string): string {
  return `'sha256-${createHash('sha256').update(content).digest('base64')}'`;
}

/** Value of one directive (`script-src`...), or undefined when the policy does not set it. */
export function directive(policy: string, name: string): string | undefined {
  for (const part of policy.split(';')) {
    const [token, ...rest] = part.trim().split(/\s+/);
    if (token?.toLowerCase() === name) return rest.join(' ');
  }
  return undefined;
}

/** Problems found; an empty list means the page is covered by its policy. */
export function cspProblems(html: string, policy: string | null | undefined): string[] {
  if (!policy) return ['no Content-Security-Policy header'];
  const problems: string[] = [];
  for (const name of ['script-src', 'style-src'] as const) {
    const value = directive(policy, name);
    if (value === undefined) problems.push(`${name} is not set`);
    else if (/'unsafe-inline'|'unsafe-eval'/.test(value))
      problems.push(`${name} allows unsafe sources`);
  }
  for (const required of ["object-src 'none'", "frame-ancestors 'none'", "base-uri 'self'"]) {
    const [name, ...value] = required.split(' ');
    if (directive(policy, name ?? '') !== value.join(' ')) problems.push(`missing ${required}`);
  }
  for (const block of inlineBlocks(html)) {
    const allowed = directive(policy, `${block.kind}-src`) ?? '';
    if (!allowed.includes(sha256Source(block.content))) {
      problems.push(`inline ${block.kind} without a matching hash: ${block.content.slice(0, 60)}`);
    }
  }
  if (/<[^>]+\sstyle\s*=/i.test(html))
    problems.push('style attribute in markup (blocked by style-src)');
  if (/<[^>]+\son[a-z]+\s*=/i.test(html))
    problems.push('inline event handler attribute (blocked by script-src)');
  return problems;
}
