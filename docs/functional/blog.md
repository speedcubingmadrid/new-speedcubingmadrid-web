# Blog

Public news and tutorials of the association, under `/blog`. Until phase 3 (admin editor) posts are Markdown files in the repository; the 4 posts that exist today are the tutorials of the old WordPress site (category Tutoriales, original dates of March 2024), migrated on 2026-12-13: text converted to Markdown, links to the old site replaced by the new pages (`/`, `/eventos`, `/blog/<slug>`), the original cover photos cut to 1200x630 WebP in `web/public/blog/` (same consent as the old site's banner photos, confirmed by the user). In "Cómo organizar una competición" the step "ingresa la competición en el calendario" now asks to tell the AMS by e-mail, since `/eventos` only shows the calendar.

## What visitors see

| URL | Content |
| --- | --- |
| `/blog` | All published posts, newest first, with the category filter ("Todas" plus every category that has posts) and a link to the RSS feed |
| `/blog/categoria/<categoria>` | Same list filtered by one category. The filter is a path, not `?categoria=`, so the page is cached like any other. A category without posts is **hidden** and its URL answers 404 |
| `/blog/<slug>` | One post: title, date in Spanish ("5 de enero de 2026"), category link, reading time, optional cover image and the text, in a 60rem (960 px) column |
| `/blog/rss.xml` | RSS 2.0 feed with the 20 newest posts (title, link, date, category, excerpt) |

Drafts (`draft: true`) are never shown, listed or included in the feed.

## Categories

Defined centrally in `content/blog/categories.json` (order = order of the filter): Tutoriales, Anuncios AMS, Competiciones, Eventos. Every post must use one of these slugs, otherwise the blog fails to load (so a typo is caught before publishing). "Eventos" is intentionally empty today to show that empty categories are hidden.

## Editing a post (until the phase-3 editor)

Each post is `content/blog/<slug>.md`: YAML frontmatter plus Markdown body (headings `##`/`###`, lists, links, images over https; raw HTML is stripped).

```yaml
---
title: "Título de la entrada"
slug: titulo-de-la-entrada        # kebab-case, unique; becomes /blog/titulo-de-la-entrada
date: "2026-03-10"                # YYYY-MM-DD, quoted
category: tutoriales              # slug from categories.json
excerpt: "Resumen de una o dos frases (lista, RSS, Open Graph)."
cover: /blog/titulo-de-la-entrada.webp   # optional
coverAlt: "Descripción de la imagen"     # optional, empty = decorative
coverWidth: 1200                         # optional, default 1200
coverHeight: 630                         # optional, default 630
draft: false                      # true = never published
placeholder: true                 # remove when the text is real
---
```

- Cover image: WebP, ideally 1200x630 (ratio about 1.9:1), under `web/public/blog/<file>.webp` and referenced as `/blog/<file>.webp`. Set `coverWidth`/`coverHeight` to the real size so the page does not jump while loading.
- The slugs `categoria` and `rss` are reserved.
- Content changes need a web restart or a cache purge (pages are cached for 10 minutes), see [web frontend](../technical/web-frontend.md).

Back to [functional index](README.md).
