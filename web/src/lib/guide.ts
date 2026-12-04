import { renderMarkdown } from './markdown';
import { slugify, uniqueSlug } from './slug';

// Parents' guide: `##` = block, `###` = question, everything else under a question = its answer.
// Pure parsing; the page and the file loading live elsewhere.

export interface GuideQuestion {
  id: string;
  question: string;
  answerMarkdown: string;
}

export interface GuideBlock {
  id: string;
  title: string;
  /** Text between the block heading and its first question (rendered above the questions). */
  introMarkdown: string;
  questions: GuideQuestion[];
}

export interface ParsedGuide {
  /** Text before the first `##`. */
  introMarkdown: string;
  blocks: GuideBlock[];
}

const FENCE = /^\s{0,3}(```|~~~)/;
const H2 = /^##\s+(.+?)\s*#*\s*$/;
const H3 = /^###\s+(.+?)\s*#*\s*$/;

/** Strips the most common inline Markdown from a heading so ids and labels are plain text. */
export function plainHeading(text: string): string {
  return text
    .replace(/!?\[([^\]]*)\]\([^)]*\)/g, '$1')
    .replace(/[*_`~]/g, '')
    .trim();
}

export function parseGuide(markdown: string): ParsedGuide {
  const lines = markdown.replace(/\r\n?/g, '\n').split('\n');
  const used = new Set<string>();
  const intro: string[] = [];
  const blocks: GuideBlock[] = [];
  let block: GuideBlock | null = null;
  let question: GuideQuestion | null = null;
  let buffer: string[] = intro;
  let inFence = false;

  const flush = () => {
    const text = buffer.join('\n').trim();
    if (question) question.answerMarkdown = text;
    else if (block) block.introMarkdown = text;
    else intro.splice(0, intro.length, ...(text ? [text] : []));
    buffer = [];
  };

  for (const line of lines) {
    if (FENCE.test(line)) inFence = !inFence;
    const h2 = inFence ? null : H2.exec(line);
    const h3 = inFence ? null : H3.exec(line);
    if (h2?.[1]) {
      flush();
      const title = plainHeading(h2[1]);
      block = {
        id: uniqueSlug(slugify(title, 'bloque'), used),
        title,
        introMarkdown: '',
        questions: [],
      };
      blocks.push(block);
      question = null;
      buffer = [];
    } else if (h3?.[1]) {
      flush();
      // A question before any block gets an implicit block so nothing is lost.
      if (!block) {
        block = {
          id: uniqueSlug('preguntas', used),
          title: 'Preguntas',
          introMarkdown: '',
          questions: [],
        };
        blocks.push(block);
      }
      const text = plainHeading(h3[1]);
      question = {
        id: uniqueSlug(slugify(text, 'pregunta'), used),
        question: text,
        answerMarkdown: '',
      };
      block.questions.push(question);
      buffer = [];
    } else {
      buffer.push(line);
    }
  }
  flush();
  return { introMarkdown: intro.join('\n').trim(), blocks };
}

/** Rendered (sanitised) HTML for a guide fragment. */
export const renderFragment = (markdown: string): string =>
  markdown ? renderMarkdown(markdown) : '';

export const countQuestions = (guide: ParsedGuide): number =>
  guide.blocks.reduce((n, b) => n + b.questions.length, 0);
