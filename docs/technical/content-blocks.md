# Content blocks

Pages are `content/pages/<slug>.json`: `{ slug, title, description, ogImage?, blocks: Block[] }`. Schemas live in `web/src/blocks/schemas.ts` (zod); `Block = z.discriminatedUnion('type', …)`. Every block accepts an optional `hidden: true` (skipped by `PageRenderer`). A page without a visible `hero` block gets its `title` as the single `<h1>` (pass `title` to `PageRenderer`; the hero renders the `<h1>` otherwise). Links (`href`) must be an internal path (`/x`), `https://` URL or `mailto:` (so no `javascript:`, `data:` or `//host`). Image `src` must be an **internal path** (`/media/...`): the CSP allows images from our own origin only (`img-src 'self' data:`). Rich text is Markdown rendered with `marked` and sanitised with `sanitize-html` (allow-list of tags and `https`/`mailto` schemes for links; images keep only internal paths, an absolute image URL is removed); raw HTML never reaches the page.

## Catalogue

| `type` | Fields (`?` optional) |
| --- | --- |
| `hero` | `title`, `subtitle?`, `image?{src,alt}`, `cta?{label,href}` |
| `textImage` | `title`, `markdown`, `image?`, `imagePosition` (`left`/`right`, default `right`), `imageStyle?` (`photo` default: half the row, 4:3, shadow; `logo`: at most 16rem, whole, centred, text column twice as wide), `cta?{label,href}` (button under the text; https links open with `rel=noopener noreferrer`) |
| `cards` | `title?`, `items[1..12]{title,text?,href?,unavailable?,image?}` (`unavailable: true` = the link shows the "no disponible" toast) |
| `team` | `title?`, `members[1..50]{name,role,photo?,wcaId?}` (WCA ID `^\d{4}[A-Z]{4}\d{2}$`, links to the WCA profile) |
| `faq` | `title?`, `items[1..50]{question,answerMarkdown}` |
| `sponsors` | `title?`, `items[1..30]{name,href?,logo?}` |
| `cta` | `title`, `text?`, `primary{label,href}`, `secondary?` |
| `documentList` | `title?`, `items[1..100]{title,href,description?,format?}` |
| `competitionList` | `title?`, `emptyText?`, `items[0..50]{name,date (YYYY-MM-DD),city?,href?}`; renders the items it is given (the page will inject API data later) |
| `richText` | `markdown`. Consecutive `richText` blocks read as one text (no double section padding between them). Start the Markdown at `##`: `#` is not allowed (the page title is the `<h1>`) and its text would show as a loose line |
| `notice` | `kind` (`placeholder` default, or `draft`): visible "provisional" banner with fixed text from `lib/placeholders.ts`; remove it when the real content is in (added in M1.4, additive) |

Example:

```json
{
  "slug": "ejemplo",
  "title": "Ejemplo",
  "description": "Página de ejemplo.",
  "blocks": [
    { "type": "hero", "title": "Hola", "cta": { "label": "Hazte socio", "href": "/hazte-socio" } },
    { "type": "faq", "items": [{ "question": "¿Qué es?", "answerMarkdown": "Una **asociación**." }] },
    { "type": "richText", "markdown": "Texto", "hidden": true }
  ]
}
```

## Other Markdown content

Not block pages: `content/blog/*.md` (+ `categories.json`) and `content/guia-padres.md` are Markdown with their own zod-validated frontmatter, documented in [web-frontend.md](web-frontend.md#blog-and-parents-guide). They are not part of the exported block schemas.

## JSON Schema export

`npm run export:schemas` (in `web/`) writes `content/schemas/block-<type>.json` and `page.json` using zod's native `z.toJSONSchema` (draft 2020-12, input side, so defaults are optional). The files are committed. The phase-3 admin editor generates its forms from them, so they are a **contract**: change schemas additively (new optional fields, new block types); renaming or removing fields or tightening limits requires migrating existing `content/` and the stored pages. Re-run the export and commit the result with every schema change.

## Adding a block type

Add the zod schema and include it in `Block` and `blockSchemas` (`schemas.ts`), create `<Name>.astro`, add the `case` in `PageRenderer.astro`, add valid/invalid fixtures in `schemas.test.ts`, run `npm run export:schemas`, and document it here.
