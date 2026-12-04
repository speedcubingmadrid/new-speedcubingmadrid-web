# Parents' guide

`/guia-padres`: a single page for families, translated and adapted from the UK Cube Association (UKCA) Parents' Guide, with their permission. The credit "Traducción y adaptación del Parents' Guide de la UK Cube Association, con su permiso." is shown at the top. The text there today is **placeholder** until the translated guide arrives (U-09); legal review of the passages tied to UK law is a separate task (M1.8).

## What visitors see

- Title, short introduction and credit, then the **PDF**: a download button when the file exists, otherwise "PDF disponible próximamente" (never a broken link).
- A generated **index** (blocks, each with its questions).
- Blocks (`h2`) with collapsible questions (`h3` inside a native `<details>`): click, Enter or Space opens one.
- Every question has a stable link, e.g. `/guia-padres#que-es-la-wca`. Opening that link expands the question and scrolls to it. With JavaScript, each question also has a "Copiar enlace" button (announced to screen readers as "Enlace copiado"). Without JavaScript the page still works: questions open natively and index links jump to them.

The link is derived from the question text (lower case, no accents). If two headings give the same link, the second gets `-2`, the third `-3`... Changing a question's wording changes its link, so avoid rewording once the guide is public.

## Linked from

Home (card "Guía para padres"), `/speedcubing` (text) and `/hazte-socio` (text above the wizard).

## Replacing the placeholder with the real guide

1. Replace the body of `content/guia-padres.md` with the translated text. Structure: `## Block title` for each of the 10 blocks, `### Question` for each question (about 47), answer in Markdown below it (paragraphs, lists, links, bold; headings inside answers should be `####`). Text before the first `##` is the introduction. Do not use `###` for anything that is not a question.
2. In the frontmatter, remove `placeholder: true` (or set it to `false`) to drop the provisional banner; adjust `title` and `description` if needed.
3. Put the PDF at `web/public/documentos/guia-padres.pdf` (the path in the frontmatter `pdf:`); the button appears as soon as the file is served, no code change. Remove the `pdf:` line to never show the PDF slot.
4. Restart the web or purge the cache.

Back to [functional index](README.md).
