import { parse } from 'yaml';

export interface SplitDocument {
  data: Record<string, unknown>;
  body: string;
}

/** Splits a Markdown file into YAML frontmatter (between `---` lines) and body. No frontmatter = empty data. */
export function splitFrontmatter(raw: string): SplitDocument {
  const stripped = raw.charCodeAt(0) === 0xfeff ? raw.slice(1) : raw; // BOM
  const text = stripped.replace(/\r\n?/g, '\n');
  const match = /^---\n([\s\S]*?)\n---[ \t]*(?:\n|$)/.exec(text);
  if (!match) return { data: {}, body: text };
  const parsed: unknown = parse(match[1] ?? '');
  if (
    parsed !== null &&
    parsed !== undefined &&
    (typeof parsed !== 'object' || Array.isArray(parsed))
  ) {
    throw new Error('Frontmatter must be a YAML mapping');
  }
  return {
    data: (parsed as Record<string, unknown> | null) ?? {},
    body: text.slice(match[0].length),
  };
}
