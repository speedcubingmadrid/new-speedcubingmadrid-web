import { describe, expect, it } from 'vitest';
import { splitFrontmatter } from './frontmatter';
import { countQuestions, parseGuide, plainHeading, renderFragment } from './guide';

const SAMPLE = `Intro **text**.

## Qué es el speedcubing

### ¿Qué es?

Respuesta uno.

Segundo párrafo.

### ¿Qué es?

Duplicada.

## Vocabulario

Texto de bloque.

### DNF

\`\`\`
## no es un bloque
\`\`\`
`;

describe('parseGuide', () => {
  const guide = parseGuide(SAMPLE);

  it('splits intro, blocks and questions', () => {
    expect(guide.introMarkdown).toBe('Intro **text**.');
    expect(guide.blocks.map((b) => b.title)).toEqual(['Qué es el speedcubing', 'Vocabulario']);
    expect(guide.blocks[0]?.questions.map((q) => q.question)).toEqual(['¿Qué es?', '¿Qué es?']);
    expect(countQuestions(guide)).toBe(3);
  });

  it('keeps multi-paragraph answers and block intros', () => {
    expect(guide.blocks[0]?.questions[0]?.answerMarkdown).toBe(
      'Respuesta uno.\n\nSegundo párrafo.',
    );
    expect(guide.blocks[1]?.introMarkdown).toBe('Texto de bloque.');
  });

  it('derives stable unique ids (accents stripped, collisions suffixed)', () => {
    expect(guide.blocks[0]?.id).toBe('que-es-el-speedcubing');
    expect(guide.blocks[0]?.questions.map((q) => q.id)).toEqual(['que-es', 'que-es-2']);
    const ids = guide.blocks.flatMap((b) => [b.id, ...b.questions.map((q) => q.id)]);
    expect(new Set(ids).size).toBe(ids.length);
  });

  it('does not treat headings inside code fences as structure', () => {
    expect(guide.blocks).toHaveLength(2);
    expect(guide.blocks[1]?.questions[0]?.answerMarkdown).toContain('## no es un bloque');
  });

  it('handles CRLF and a question without a block', () => {
    const g = parseGuide('### Suelta\r\n\r\nRespuesta\r\n');
    expect(g.blocks[0]?.title).toBe('Preguntas');
    expect(g.blocks[0]?.questions[0]).toMatchObject({ id: 'suelta', answerMarkdown: 'Respuesta' });
  });

  it('returns no blocks for an empty document', () => {
    expect(parseGuide('')).toEqual({ introMarkdown: '', blocks: [] });
  });

  it('block id and question id never collide', () => {
    const g = parseGuide('## Vocabulario\n### Vocabulario\nx');
    expect(g.blocks[0]?.id).toBe('vocabulario');
    expect(g.blocks[0]?.questions[0]?.id).toBe('vocabulario-2');
  });
});

describe('helpers', () => {
  it('plainHeading strips inline markdown', () => {
    expect(plainHeading('¿Qué es **WCA**? [más](https://x.es)')).toBe('¿Qué es WCA? más');
  });
  it('renderFragment sanitises and tolerates empty text', () => {
    expect(renderFragment('')).toBe('');
    expect(renderFragment('hola <script>x</script>')).not.toContain('<script');
  });
});

describe('splitFrontmatter', () => {
  it('parses YAML frontmatter and returns the body', () => {
    const doc = splitFrontmatter('---\ntitle: "A"\nplaceholder: true\n---\n\nBody');
    expect(doc.data).toEqual({ title: 'A', placeholder: true });
    expect(doc.body).toBe('\nBody');
  });
  it('treats a file without frontmatter as body only', () => {
    expect(splitFrontmatter('Hola')).toEqual({ data: {}, body: 'Hola' });
  });
  it('keeps date-like values as strings', () => {
    expect(splitFrontmatter('---\ndate: 2026-01-05\n---\n').data.date).toBe('2026-01-05');
  });
  it('rejects non-mapping frontmatter', () => {
    expect(() => splitFrontmatter('---\n- a\n---\n')).toThrow();
  });
});
