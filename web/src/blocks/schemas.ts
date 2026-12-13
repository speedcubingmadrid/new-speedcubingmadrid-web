// Block schemas = contract of content/pages/*.json and (phase 3) of the admin editor.
// Keep them stable: additive changes only; exported JSON Schemas drive editor forms.
import { z } from 'zod';

const text = (max = 300) => z.string().trim().min(1).max(max);
/** Internal path ("/x"), https URL or mailto. Blocks javascript:, data: and protocol-relative URLs. */
export const linkHref = z
  .string()
  .trim()
  .min(1)
  .max(500)
  .refine((v) => /^(\/(?!\/)|https:\/\/|mailto:)/.test(v), {
    message: 'Must be an internal path, https:// URL or mailto:',
  });
/** Images are served from our own origin only (CSP `img-src 'self' data:`): an internal path, no external URL. */
export const imageSrc = z
  .string()
  .trim()
  .min(1)
  .max(500)
  .regex(/^\/(?!\/)/, 'Must be an internal path (/...): external images are blocked by the CSP');
const image = z.object({ src: imageSrc, alt: z.string().max(200) });
/** `unavailable`: the target page is not built yet; the link shows the "no disponible" toast (`href` is the no-JS fallback). */
const cta = z.object({ label: text(80), href: linkHref, unavailable: z.boolean().optional() });

const base = { hidden: z.boolean().optional() };

export const heroBlock = z.object({
  ...base,
  type: z.literal('hero'),
  title: text(120),
  subtitle: z.string().max(300).optional(),
  image: image.optional(),
  cta: cta.optional(),
});

export const textImageBlock = z.object({
  ...base,
  type: z.literal('textImage'),
  title: text(120),
  markdown: text(5000),
  image: image.optional(),
  imagePosition: z.enum(['left', 'right']).default('right'),
  /** `photo` (default) fills half the row; `logo` is shown smaller and centred beside a wider text. */
  imageStyle: z.enum(['photo', 'logo']).optional(),
  /** Optional button under the text (e.g. "Ir a la WCA"). */
  cta: cta.optional(),
});

export const cardsBlock = z.object({
  ...base,
  type: z.literal('cards'),
  title: z.string().max(120).optional(),
  items: z
    .array(
      z.object({
        title: text(100),
        text: z.string().max(400).optional(),
        href: linkHref.optional(),
        /** Target not built yet: the link shows the "no disponible" toast. */
        unavailable: z.boolean().optional(),
        image: image.optional(),
      }),
    )
    .min(1)
    .max(12),
});

export const teamBlock = z.object({
  ...base,
  type: z.literal('team'),
  title: z.string().max(120).optional(),
  members: z
    .array(
      z.object({
        name: text(100),
        role: text(100),
        photo: image.optional(),
        wcaId: z
          .string()
          .regex(/^\d{4}[A-Z]{4}\d{2}$/, 'Invalid WCA ID')
          .optional(),
      }),
    )
    .min(1)
    .max(50),
});

export const faqBlock = z.object({
  ...base,
  type: z.literal('faq'),
  title: z.string().max(120).optional(),
  items: z
    .array(z.object({ question: text(200), answerMarkdown: text(3000) }))
    .min(1)
    .max(50),
});

export const sponsorsBlock = z.object({
  ...base,
  type: z.literal('sponsors'),
  title: z.string().max(120).optional(),
  items: z
    .array(z.object({ name: text(100), href: linkHref.optional(), logo: image.optional() }))
    .min(1)
    .max(30),
});

export const ctaBlock = z.object({
  ...base,
  type: z.literal('cta'),
  title: text(120),
  text: z.string().max(400).optional(),
  primary: cta,
  secondary: cta.optional(),
});

export const documentListBlock = z.object({
  ...base,
  type: z.literal('documentList'),
  title: z.string().max(120).optional(),
  items: z
    .array(
      z.object({
        title: text(150),
        href: linkHref,
        description: z.string().max(300).optional(),
        format: z.string().max(10).optional(),
      }),
    )
    .min(1)
    .max(100),
});

export const competitionListBlock = z.object({
  ...base,
  type: z.literal('competitionList'),
  title: z.string().max(120).optional(),
  emptyText: z.string().max(200).optional(),
  items: z
    .array(
      z.object({
        name: text(150),
        date: z.string().regex(/^\d{4}-\d{2}-\d{2}$/, 'Expected YYYY-MM-DD'),
        city: z.string().max(100).optional(),
        href: linkHref.optional(),
      }),
    )
    .max(50)
    .default([]),
});

export const richTextBlock = z.object({
  ...base,
  type: z.literal('richText'),
  markdown: text(20000),
});

/** Visible marker for provisional content (`placeholder` = U-08 texts, `draft` = U-11 legal texts). */
export const noticeBlock = z.object({
  ...base,
  type: z.literal('notice'),
  kind: z.enum(['placeholder', 'draft']).default('placeholder'),
});

export const Block = z.discriminatedUnion('type', [
  heroBlock,
  textImageBlock,
  cardsBlock,
  teamBlock,
  faqBlock,
  sponsorsBlock,
  ctaBlock,
  documentListBlock,
  competitionListBlock,
  richTextBlock,
  noticeBlock,
]);
export type Block = z.infer<typeof Block>;
export type BlockType = Block['type'];

export const blockSchemas = {
  hero: heroBlock,
  textImage: textImageBlock,
  cards: cardsBlock,
  team: teamBlock,
  faq: faqBlock,
  sponsors: sponsorsBlock,
  cta: ctaBlock,
  documentList: documentListBlock,
  competitionList: competitionListBlock,
  richText: richTextBlock,
  notice: noticeBlock,
} as const;

export const Page = z.object({
  slug: z.string().regex(/^[a-z0-9]+(-[a-z0-9]+)*$/),
  title: text(120),
  description: text(300),
  ogImage: linkHref.optional(),
  blocks: z.array(Block),
});
export type Page = z.infer<typeof Page>;
