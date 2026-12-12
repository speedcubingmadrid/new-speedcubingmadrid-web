# Public site

Spanish-language public website of the AMS, built from block-based pages (see [content blocks](../technical/content-blocks.md) and [web frontend](../technical/web-frontend.md)).

## Current state (M1.4 pages built with placeholder content)

| Page | Status |
| --- | --- |
| `/` (Inicio) | Hero, access cards (Liga, Speedcubing, Eventos, Tutoriales), sample competition, join/donate call to action. **Placeholder text** |
| `/speedcubing` | What speedcubing is, the association, and board / Communication / Software teams. **Placeholder text and fake team entries** |
| `/documentos` | List of documents (statutes, internal rules, league rules). **Entries point to `/contacto` until the PDFs exist** |
| `/eventos` | Implemented: upcoming WCA competitions, Madrid then España, see [events](events.md) |
| `/socios` | Implemented: public list of members who agreed to appear (see [public members list](public-members-list.md)) |
| `/contacto` | Contact form, contact e-mail and FAQ with the new age rules (see below) |
| `/hazte-socio` | Benefits, price and age rules above the join wizard (see [membership](membership.md)) |
| `/legal/aviso-legal`, `/legal/privacidad`, `/legal/datos-socios`, `/legal/cookies`, `/legal/condiciones-cuota` | Full **BORRADOR** texts (see [legal](legal.md)), no legal validity until reviewed |
| `404`, `500` | Friendly error pages |
| `/acceder`, `/registro`, `/recuperar`, `/confirmar-correo`, `/cuenta` | Implemented, see [accounts](accounts.md) |
| `/blog`, `/blog/categoria/<slug>`, `/blog/<slug>`, `/blog/rss.xml` | Implemented with **placeholder posts**, see [blog](blog.md) |
| `/guia-padres` | Implemented with **placeholder questions**, see [parents-guide](parents-guide.md) |

## Layout

- **Cookie notice** (board decision 2026-12-12): on the first visit a bar at the bottom says the site only uses technical cookies, with "Más información" (`/legal/cookies`) and "Entendido". Closing it is remembered on the device (`localStorage` key `ams-cookie-notice`); there is nothing to accept or reject. It is fixed to the bottom, so it does not move the page.

- Header, main menu (in this order): **Inicio**, **Speedcubing**, **Liga AMS** (not available yet: the old WordPress league page is retired with the old site, so the item shows the toast; submenu: Liga Familiares), **Eventos**, **Contacto** (links to `/contacto`; submenu: Colaboración), **Galería** (members only), **Blog**, **Documentos**. The menu holds no user items.
- Look: replicates the association's previous site (D-061): white header with only the AMS logo (it links home; screen readers hear "Inicio — Asociación Madrileña de Speedcubing"), uppercase navigation with a blue underline on the current page, a big banner with a white uppercase title on every page (a photo with a dark overlay on the home, Speedcubing, Eventos, Contacto and Blog; plain blue elsewhere), a red "¿Qué hacemos?" band with orange buttons, green competition cards, a brown "¿Te interesa ayudarnos?" band and a dark footer. All text uses the Montserrat font. Shared links show the logo as the preview image. On computers the header stays visible while scrolling (soft shadow); on phones and tablets the menu collapses behind a "Menú" button.
- Header, **user area** (separate slim bar at the top-right, above the logo and the menu, outside the menu): signed out: **Acceder / Registro** and a **Hazte socio** button; signed in: **Mi cuenta** (plus **Hazte socio** if not a member); members: **Área socios** (Documentos de socios, Listado de socios, Cancelar suscripción) before Mi cuenta; board members (web role `board` only, D-054): an **Admin** button linking to the admin panel `/admin/` (the panel still asks for the admin login). On mobile the user area stays visible above the logo row, outside the "Menú" panel.
- The member-only (Galería) and sign-in-dependent items (the whole user area) appear a moment after the page loads (the page asks who is visiting); until then nothing of them is shown and their space is reserved, so the header does not jump. The public items work without JavaScript.
- Dropdowns (Liga AMS, Contacto, Área socios): the caret button opens them (click, Enter/Space, arrow keys); Escape, a click outside or moving focus away closes them. Parents that have a page (Contacto) stay normal links; Liga AMS shows the toast. On mobile (up to 56 rem) the menu collapses behind a "Menú" button and the submenus are always expanded inside it.
- **Pages not built yet** show a toast, "Esta página aún no está disponible" (bottom of the screen, disappears after about 4 seconds, announced to screen readers), instead of navigating: Liga AMS (menu item and the home card), Liga Familiares, Colaboración, Galería and Dona (the Dona button on the home page and the footer link). No link points to the old WordPress site: it will not be kept once the new web is live. Any link can opt in with `data-unavailable`; for content blocks set `"unavailable": true` on a `cta`/hero link or a `cards` item (its `href` is only the no-JavaScript fallback).
- **Members area**: `/area-socios/documentos` (documents reserved for members, grouped as Actas de asamblea, Cuentas and Otros documentos) and `/area-socios/cancelar` (cancel or keep the subscription), see [membership](membership.md). `/socios` (the public list of members who chose to appear) stays public; the menu only links to it.
- Footer (dark): "Asociaciones amigas" with the logos of WCA, AES, EuskalCubing, ACSC and AAS (each opens the association's site in a new tab), then the copyright with the **Dona** button (toast, not available yet), the legal links (Aviso legal, Privacidad, Cookies) plus Contáctanos, and "Síguenos" with icons, as on the old site (Instagram, X, LinkedIn, GitHub, Facebook, YouTube). The columns stack on mobile.
- Skip-to-content link; no cookies, no third-party requests, no external fonts.
- Search engines: `/sitemap.xml` lists the public pages, blog posts and categories; `/robots.txt` keeps personal pages (account, join, members area, admin, API) out of crawls, and the staging site is closed to all crawlers. The home carries structured data (`Organization`) for search results. Personal pages are also marked `noindex`.
- On the staging instance (`PUBLIC_MODE=staging`) a "Web en pruebas" banner is shown and search engines are told not to index.

## Placeholders to replace

Provisional content is always marked with a visible banner: **"Texto provisional — pendiente de revisión (U-08)"** (texts) or **"BORRADOR — pendiente de texto legal (U-11)"** (legal). Remove the banner (the `notice` block in each page JSON, or `<PlaceholderNotice>` in the `.astro` pages, or `placeholder: true` in the frontmatter of blog posts and of `guia-padres.md`) when the real text goes in.

| Where | What is placeholder | Replace with | Input |
| --- | --- | --- | --- |
| `content/pages/inicio.json` | Texts taken from the old WordPress site (D-057), no banner; the competition list is empty until the WCA feed (M1.8) | Board review of the copy | U-08 |
| `content/pages/speedcubing.json` | Texts from the old site (D-057); the banner stays only above the three team blocks (real role titles from the old site, fake names "Persona Ejemplo N", fake WCA IDs `2000EJEM01/02`, no photos) | Real names, photos and WCA IDs of the board and teams | U-08, U-07 |
| `content/pages/documentos.json` | Three entries (statutes, internal rules, league rules) linking to `/contacto` | Real PDF links (and more documents) | U-08 |
| `content/pages/legal-*.json` (5 pages) | Full draft legal text with `[[...]]` placeholders ([legal](legal.md)) | Legal data + advisor review | U-11 |
| `web/src/pages/contacto.astro` | FAQ from the old site plus the new age rules (D-057), no banner | Board review | U-08 |
| `web/src/pages/hazte-socio/index.astro` | Benefits, price and the "sin ánimo de lucro" paragraph from the old site (D-057), no banner | Board review | U-08 |
| `JoinWizard` fee summary | Short summary, links to `/legal/condiciones-cuota` | Legal text | U-11 |
| `web/src/layouts/Base.astro` | Colours, Montserrat headings, logo, favicon and share image come from the current AMS logo (D-060); partner logos in the footer are still missing | Confirm palette and final vector logo; partner logos, real links | U-07 |
| `web/src/lib/client/menu.ts`, footer in `Base.astro`, Dona button in `content/pages/inicio.json` | Liga AMS (menu + home card), Liga Familiares, Colaboración, Galería and Dona only show the toast "Esta página aún no está disponible" | Real pages: set `href` and drop `unavailable: true` (menu) or `data-unavailable` (footer) | U-07 |
| `content/blog/entrada-ejemplo-1.md` to `entrada-ejemplo-4.md` | The 4 posts (fake titles "Entrada de ejemplo N (provisional)", lorem text, no cover image). Each shows the banner because of `placeholder: true` | Delete the four files and add one `content/blog/<slug>.md` per real post (frontmatter fields `title`, `slug`, `date` as "YYYY-MM-DD", `category`, `excerpt`, optional `cover`/`coverAlt`/`coverWidth`/`coverHeight`, no `placeholder`). Cover images: WebP, about 1200x630, in `web/public/blog/<file>.webp`, referenced as `cover: /blog/<file>.webp`. See [blog](blog.md) | U-08 |
| `content/blog/categories.json` | Four categories; "Eventos" is empty on purpose (hidden until a post uses it) | Confirm names/order; add or remove categories | U-08 |
| `content/guia-padres.md` | 10 blocks with 2 or 3 invented questions each and provisional answers; frontmatter `placeholder: true` | Paste the translated guide (`##` block, `###` question), remove `placeholder: true`. See [parents-guide](parents-guide.md) | U-09 |
| `web/public/documentos/guia-padres.pdf` | Does not exist: the page shows "PDF disponible próximamente" | Put the PDF at this path (nothing else to change) | U-09 |

## Contact (`/contacto`)

- Form: name, e-mail, subject (General, Socios, Liga, Competiciones, Otro), message (10 to 5000 characters, with a live counter), the privacy checkbox (link to `/legal/privacidad`) and the anti-spam check. A line explains: "Solo usamos tus datos para responderte; no guardamos el mensaje." On success: "Mensaje enviado", and the sender also gets a copy by e-mail.
- Also shows the contact e-mail `contacto@speedcubingmadrid.org`.
- An FAQ with the old site questions (organise a competition, WCA, how to compete, speed, categories) and the new age rules: any age can join; under 18 with a guardian; under 14 the guardian gives the consents; in the assembly, voice from 14 and voice and vote from 18 (board 2026-12-12).
- The page is public and cached like the rest; the form sends its data directly to the API from the browser.
