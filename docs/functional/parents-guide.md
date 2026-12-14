# Parents' guide

`/guia-padres`: a single page for families, translated and adapted from the UK Cube Association (UKCA) Parents' Guide, with their permission. The credit "Traducción y adaptación del Parents' Guide de la UK Cube Association, con su permiso." is shown at the top. Since 2026-12-14 the page holds the real guide: the AMS adaptation to Spain (WCA, AES and AMS instead of the UK bodies, so there are no UK-law passages left to review), 9 blocks and 44 questions, and its PDF. The web text follows the PDF with small fixes (see 'Keeping the web and the PDF in step').

## What visitors see

- Title, short introduction and credit, then the **PDF**: a download button when the file exists, otherwise "PDF disponible próximamente" (never a broken link).
- A generated **index** (blocks, each with its questions).
- Blocks (`h2`) with collapsible questions (`h3` inside a native `<details>`): click, Enter or Space opens one.
- Every question has a stable link, e.g. `/guia-padres#que-es-la-wca`. Opening that link expands the question and scrolls to it. With JavaScript, each question also has a "Copiar enlace" button (announced to screen readers as "Enlace copiado"). Without JavaScript the page still works: questions open natively and index links jump to them.

The link is derived from the question text (lower case, no accents). If two headings give the same link, the second gets `-2`, the third `-3`... Changing a question's wording changes its link, so avoid rewording once the guide is public.

## Linked from

Home (card "Guía para padres"), `/speedcubing` (text) and `/hazte-socio` (text above the wizard).

## Changing the guide

1. Edit `content/guia-padres.md`. Structure: `## Block title` for each block, `### Question` for each question, answer in Markdown below it (paragraphs, lists, links, bold; headings inside answers should be `####`). Text before the first `##` is the introduction. Do not use `###` for anything that is not a question.
2. The frontmatter has no `placeholder` any more (`placeholder: true` would bring back the provisional banner); adjust `title` and `description` if needed.
3. Put the PDF at `web/public/docs/guia-padres-madres.pdf` (the path in the frontmatter `pdf:`); the button appears as soon as the file is served, no code change. Remove the `pdf:` line to never show the PDF slot.
4. Restart the web or purge the cache.

## Keeping the web and the PDF in step

The PDF is the document the board edits (Google Docs export). The web page is a Markdown transcription of it (`content/guia-padres.md`): jargon in **bold** instead of the PDF's blue italics, cross-references as links to the question on the same page, links with readable text. When the board changes the document, replace the PDF and update the Markdown in the same change. A question whose wording changes gets a new link (`#...`), so keep wording stable.

Back to [functional index](README.md).
