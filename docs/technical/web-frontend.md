# Web frontend (Astro)

The public site lives in `web/` (Astro 7, `output: 'server'`, `@astrojs/node` standalone, React integration for future islands). Content comes from JSON files in `content/` (see [content-blocks.md](content-blocks.md)); dynamic data will come from the API server-side.

## Structure

```
web/
├── astro.config.mjs        # server output, node adapter, site from PUBLIC_SITE_URL, checkOrigin
├── src/
│   ├── layouts/Base.astro  # header, nav, footer, staging banner
│   ├── blocks/             # one .astro per block + schemas.ts + PageRenderer.astro
│   ├── lib/                # api.ts, content.ts (getPage), markdown.ts, cache.ts, competitions.ts,
│   │                       # seo.ts + site.ts, blog.ts + blog-content.ts, guide.ts + guide-content.ts, slug.ts, frontmatter.ts
│   │   └── client/         # browser-only helpers: http, errors, schemas, altcha, return-url, step-restore...
│   ├── components/         # React islands (auth/, account/, ContactForm, AltchaField, ui)
│   ├── middleware.ts       # micro-cache + purge endpoint
│   ├── pages/              # routes (index.astro renders content/pages/inicio.json)
│   └── styles/             # tokens.css (AA-tested by tokens.test.ts), fonts.css, base.css, blocks.css, chrome.css, forms.css (see "Design system")
├── public/brand/           # generated logo, favicons, OG image (committed)
├── public/site.webmanifest
├── scripts/export-schemas.ts
├── scripts/brand-assets.mjs  # regenerates public/brand/ from the original logo
├── scripts/partner-logos.mjs # regenerates public/brand/partners/ (footer partner logos)
├── scripts/page-images.mjs   # regenerates public/images/ (banner and hero photos)
└── .env.example
```

Dependencies are pinned to exact versions (`yaml` 2.9.1 was added for Markdown frontmatter, `qrcode-generator` 2.0.4 for the 2FA QR); `package-lock.json` is committed (the Dockerfile runs `npm ci`).

## Scripts

| Script | What |
| --- | --- |
| `npm run dev` | Dev server on :4321 |
| `npm run build` | Production build into `dist/` (`node dist/server/entry.mjs` runs it) |
| `npm run preview` | Preview the build |
| `npm run lint` | ESLint (flat config, typescript-eslint, eslint-plugin-astro) |
| `npm run typecheck` | `astro check` |
| `npm test` | Vitest (schemas, sanitiser, cache, blog/guide/slug helpers, client http/errors/ALTCHA solver/returnUrl/step restoration) |
| `npm run format` | Prettier (with prettier-plugin-astro) |
| `npm run export:schemas` | Writes `content/schemas/block-*.json` and `page.json` |

## Environment variables

| Variable | Default | Purpose |
| --- | --- | --- |
| `PUBLIC_SITE_URL` | `http://localhost:4321` | Absolute URLs (canonical, OG). Read at build/start from `process.env` |
| `PUBLIC_MODE` | empty | `staging` shows the "Web en pruebas" banner and `<meta name="robots" content="noindex">` |
| `API_INTERNAL_URL` | `http://localhost:8080` | Base URL of the API for server-side calls (`http://api:8080` in compose) |
| `API_PROXY_TARGET` | `https://localhost` | `astro dev` only: where the Vite dev proxy forwards `/api` (see [Browser-side API access](#browser-side-api-access)) |
| `CACHE_PURGE_SECRET` | unset | Enables the cache purge endpoint; unset = endpoint returns 404 |
| `CONTENT_DIR` | auto | Overrides the location of the `content/` directory |
| `HOST`, `PORT` | `0.0.0.0`, `4321` in Docker | Standalone server bind |

## API helper

`src/lib/api.ts` exports `apiFetch<T>(path, options)`: server-side only, 5 s timeout, throws `ApiError` (status or `null` for network/timeout). TODO: replace with the client generated from the OpenAPI document (`@hey-api/openapi-ts`) once the API publishes it; never hand-write DTO types for real endpoints.

## Middleware: micro-cache and purge

- Anonymous `GET` requests with **no `Cookie` header** that return `200 text/html` without `Set-Cookie` are cached in process memory for **10 minutes**, keyed by path, max 200 entries. Requests **with a query string are never cached** (the key has no query, so caching them would serve the wrong variant). Paths starting with `/_`, `/api/`, `/admin` are never cached, and neither are the personal pages (`/acceder`, `/registro`, `/recuperar`, `/confirmar-correo`, `/cuenta`, `/hazte-socio` and `/area-socios` and below; `isPersonalPath` in `lib/cache.ts`). Personal pages are answered with `Cache-Control: private, no-store` by the middleware and carry `noindex` (`<Base noindex>` also sets `referrer: no-referrer`, because e-mail tokens travel in the URL). Responses carry `x-cache: HIT|MISS`.
- `POST /_internal/cache/purge` with `Authorization: Bearer <CACHE_PURGE_SECRET>` clears the cache and answers `{"purged": n}`. Compared in constant time; `401` on mismatch, `404` when the secret is unset, `405` for other methods. Callers must not send an `Origin` header (Astro `checkOrigin` rejects mismatched ones); Caddy answers `404` for `/_internal/*`, so the endpoint is only reachable from inside the Docker network (e.g. the API calling `http://web:4321`).
- The cache is per process: content changes in `content/*.json` need a restart or a purge.
- Cached responses keep their headers, including the `Content-Security-Policy` (hash-based, so it is valid for every visitor; see [security](security.md#csp-decision-hashes-not-nonces)).

## Content Security Policy

`security.csp` in `astro.config.mjs` makes Astro hash every bundled and inline script and style at build time and send the policy as a response header (also on 404/500 pages). Page code must not use inline event handlers, `style="..."` attributes or external scripts/styles. `npm test` covers `src/lib/csp-check.ts`; `node --experimental-strip-types scripts/verify-csp.ts <base-url> <paths...>` checks a running server (CI runs it after the build). Changing the policy means editing `directives` in `astro.config.mjs`.

## Routes

| Route | Source | Notes |
| --- | --- | --- |
| `/`, `/speedcubing`, `/documentos` | `content/pages/<slug>.json` | block pages; `/documentos` links the static PDFs in `web/public/docs/` |
| `/blog`, `/blog/categoria/[slug]`, `/blog/[slug]`, `/blog/rss.xml` | `content/blog/*.md` + `categories.json` | see [Blog and parents' guide](#blog-and-parents-guide); unknown/empty category or slug rewrites to 404 |
| `/guia-padres` | `content/guia-padres.md` | one page, generated index, `<details>` questions, small client script |
| `/legal/[slug]` | `content/pages/legal-<slug>.json` | one dynamic route with an allow-list (`aviso-legal`, `privacidad`, `datos-socios`, `cookies`); unknown slug rewrites to the 404 page; cacheable |
| `404`, `500` | `pages/404.astro`, `pages/500.astro` | error pages (404 sets status 404, so the micro-cache, which only stores 200, never keeps it) |
| `/eventos` | API `GET /api/competitions/upcoming?scope=spain` | server-rendered, no client JS; see below |
| `/socios` | API `GET /api/members/public` | server-rendered list with a small client-side search script; see below |
| `/liga`, `/liga/familiares` | API `GET /api/league/seasons`, `/api/league/standings`, `/api/league/seasons/{code}/competitions/{id}` | server-rendered, no client JS; `?temporada=` and `?competicion=` filters (a `method="get"` form marked `data-public-filter`, the only exception of `forms.test.ts`); data loaded in the page (`loadLeaguePage`, `lib/league.ts`) because only a page can set the status: 404 for an unknown season or competition, 503 when the API fails; query strings are never micro-cached. The banner is built from two layers: the Liga background (`BannerImage` `liga`, cover) and the crest as a centred `<picture>` (`srcset` by width, about 85 % of the banner height), no overlay, banner height `max(13rem, 100vw / 3.88)` = the background's proportion so its top and bottom are never cut (phones only lose the sides), visually hidden `<h1>` (`.banner--liga` in `base.css`); a sponsor block with `public/images/gan-logo.png` (link `rel="noopener noreferrer sponsored"`). See [league](league.md#public-api) |
| `/contacto` | static + island | `ContactForm.tsx` posts `/api/contact` client-side; page is cacheable |
| `/acceder` | island `auth/LoginForm` | login; `?returnUrl=` validated |
| `/registro` | island `auth/RegisterForm` | 3-step wizard (Cuenta, Datos, Consentimientos) posting `/api/membership/register`; ALTCHA mounted on the last step |
| `/recuperar` | islands `auth/ForgotForm` / `auth/ResetForm` | with `?token=` shows the reset form (token passed as a prop) |
| `/confirmar-correo` | island `auth/ConfirmEmail` | consumes `?token=` (confirm e-mail or finish an e-mail change) |
| `/cuenta` | island `account/AccountApp` (+ `ProfileAlert`) | tabs Datos (account data, "Tengo hijos", then `MyDataPanel`: personal data and the data export/erasure), Acceso, Socio, Liga (`LeaguePanel`, `GET /api/me/league`, texts in `lib/client/my-league.ts`; the Familiares section `FamilyRequest` asks to join or leave, `POST`/`DELETE /api/me/league/family-request`), Consentimientos, Hijos y tutores (`#hash` deep links; old `#mis-datos` scrolls to the second part of Datos) |
| `/cuenta/completar` | island `account/CompleteProfile` | guided missing-data steps |
| `/hazte-socio` | island `membership/JoinWizard` | join wizard, see [Membership join](#membership-join-and-socio-tab) |
| `/hazte-socio/gracias` | island `membership/ThankYou` | polls the session status after Stripe |
| `/area-socios/documentos` | island `account/MembersDocuments` | `GET /api/members/documents` (401 -> login, 403 -> join invitation); files are plain links to `/api/members/documents/{id}/file`; the `links` of the same answer (Google Drive) open in a new tab with `rel="noopener noreferrer"`, only `https:` addresses are rendered |
| `/area-socios/cancelar` | island `account/CancelMembership` | `cancelView()` decides the screen; `POST /api/membership/cancel` / `reactivate` |
| `/galerias`, `/galerias/[...path]` | island `galleries/GalleryBrowser` | Members-only galleries as folders (year › gallery › photographer), see [galleries](galleries.md#web-pages-pr-g2-g3) |

Account pages and `/area-socios/*` are personal: see "Middleware" for the cache rules.

## Browser-side API access

Islands call the API **same-origin** at `/api/...` (in Docker Caddy routes `/api/*` to the API). The session cookie `__Host-ams` is HttpOnly, so scripts never see it; requests use `credentials: 'same-origin'`.

- `src/lib/client/http.ts` is the fetch wrapper (`http.get/post/put/del`). Mutating calls first fetch `GET /api/auth/csrf` (`{ headerName, token }`, cached) and send `headerName: token`; a bare 400 (antiforgery failure) is retried once with a fresh token. Call `http.resetCsrf()` after login/logout because the token is bound to the user. Failures throw `ApiRequestError` (`status`, `code` from ProblemDetails, `errors` as `{ field: code[] }` from ValidationProblem with lower-camel keys, `altchaRequired`, `retryAfter`); status `0` means network error; 401 and 429 have helpers.
- `src/lib/client/errors.ts` is the **only** place mapping error codes to Spanish messages. The zod schemas in `schemas.ts` use the same codes as their messages, so `Field` renders client and server errors alike with `messageForCode`.
- Forms use React Hook Form + zod (`@hookform/resolvers`); `components/ui.tsx` (`Field`, `Alert`, `SubmitButton`) links errors and hints with `aria-describedby`/`aria-invalid`; `components/form-utils.ts` (`applyApiError`) puts server field errors on their fields. Styles: `styles/forms.css`.
- **Dev without Docker:** `astro.config.mjs` proxies `/api` to `API_PROXY_TARGET` (default `https://localhost`, i.e. Caddy of the compose stack; `secure: false` accepts its local certificate). The `__Host-` cookie is `Secure`; browsers accept it on `http://localhost`.
- `returnUrl` (`lib/client/return-url.ts`): same rule as the API (starts with `/`, not `//` or `/\`, no control characters, max 500). Invalid values fall back to `/cuenta`.
- Step restoration (`lib/client/step-restore.ts`): the active step of `/cuenta/completar` is saved in `sessionStorage` (guarded with try/catch) and taken once after the login round trip.
- Consent texts (Markdown from the API) are rendered by `lib/client/mini-markdown.ts` into React elements (headings, paragraphs, lists, bold/italic, http(s)/relative links); raw HTML is shown as text.

### Authentication check of /cuenta

Client-side: the page shell contains no personal data; `AccountApp` calls `GET /api/me` and, on 401, redirects to `/acceder?returnUrl=<path+query>`. Chosen over server-side cookie forwarding because it needs no internal API URL or cookie plumbing in Astro and cannot be broken by cache or proxy layers (the cost is a short "Cargando..." state).

### ALTCHA widget

`components/AltchaField.tsx` (in-house, no third-party widget, no external requests). It fetches `GET /api/altcha/challenge` (ALTCHA v1: `algorithm`, `challenge`, `maxnumber`, `salt`, `signature`), finds `n` with `SHA-256(salt + n) == challenge` in a Web Worker (`lib/client/altcha.worker.ts`, solver in `altcha.ts`; falls back to the main thread if workers are unavailable) and hands the base64 JSON `{ algorithm, challenge, number, salt, signature }` to the form through `onChange`. A solution is single use and expires in 5 minutes: the form bumps `resetKey` after every submit and the field re-solves by itself after 4 minutes. Status text is Spanish and announced politely (`role="status"`); it needs Web Crypto (HTTPS or localhost). Login shows it only after the API signals it: the 401 body has `altchaRequired: true` (3rd failure) or code `altcha_required`.

### `/eventos`

`pages/eventos.astro` makes one request (Spain scope; each item carries `isMadrid`) and renders two `competitionList` blocks: **Madrid** first, then **España**, with anchor links (`#madrid`, `#espana`) instead of tabs, an "Última actualización" stamp (Europe/Madrid time) and a link to the WCA. Pure helpers live in `lib/competitions.ts` (`toCompetitionItems`, `formatLastUpdated`, covered by `competitions.test.ts`); the DTO types there mirror the API (hand-written until the OpenAPI client exists). Empty list: "No hay competiciones próximas."; API failure: "No se han podido cargar las competiciones..." with HTTP **503** and `Cache-Control: no-store`, so the micro-cache does not keep the error for 10 minutes.

### `/socios`

`pages/socios.astro` fetches `GET /api/members/public` on the server (`lib/members.ts`, DTO types hand-written) and renders the counters line ("N socios activos, M visibles en esta lista"; `totalActive` counts everyone, `shown` only those who consented), a table (name, WCA ID, "Socio desde", "Socio hasta" as long Spanish dates) and a search box. Search is an inline `<script>` that filters rows by a pre-normalised `data-search` attribute (lower case, accent-free, `normalizeSearch`); without JS the full list stays visible. WCA IDs link to `https://www.worldcubeassociation.org/persons/{id}` only when they match the WCA ID format. The API already orders the list alphabetically and caches it for 1 h; the web micro-cache (10 min) sits on top, so the page is at most about 70 min behind a consent change. API failure: HTTP **503**, `Cache-Control: no-store` and "No se ha podido cargar la lista de socios...", same pattern as `/eventos`. Pure helpers (`normalizeSearch`, `formatDate`, `wcaProfileUrl`, `countersText`) are covered by `members.test.ts`. The header nav has a "Socios" link.

### Registration wizard and profile alert

- `auth/RegisterForm` is one react-hook-form form with three steps (`lib/client/registration.ts`: `validateStep`, `ageBand`, `buildRegisterBody`, `stepOfField`; pure and unit tested). Age uses the Madrid calendar date (`madridToday`, same rule as the server, incl. 29 February); a person under 18 gets the guardian block, under 14 an extra explanation. Consent texts come from the public `GET /api/membership/consent-texts` and are rendered with the safe mini-markdown (`ConsentText`, collapsible `<details>`). Submit posts `/api/membership/register`; server errors are placed on their fields (`guardian.*` mapped through `SERVER_FIELD_ALIASES`) and the wizard jumps to the first step with an error. ALTCHA is mounted only on the last step. A `text_version_stale` answer reloads the texts.
- Only the **step name** is kept in `sessionStorage` (key `/registro`, via `step-restore`); the password and every other value are never stored, so a reload at a later step keeps the step but not the data and the final submit sends the user back to the first step with errors.
- `account/ProfileAlert` (inside `AccountApp`, above the tabs, refetched on tab change) calls `/api/me/profile` and `/api/me/consents`; when `needsAttention` (profile incomplete or guardian decision pending) it renders a `role="status"` notice listing `pendingSteps` with a "Completar perfil" link to `/cuenta/completar`. It is client-side only.
- `LoginForm`: with no explicit `returnUrl`, after a successful login it reads the profile and uses `postLoginTarget` (`lib/client/return-url.ts`) to go to `/cuenta/completar` when the profile needs attention, otherwise `/cuenta`.
- No badge on the site header's "Mi cuenta" link: the header is server-rendered and micro-cached, and the session cookie is HttpOnly (`__Host-ams`), so there is no JS-readable hint that tells anonymous from signed-in visitors without a request. Skipped on purpose.

### Membership join and Socio tab

Behaviour for users: [../functional/membership.md](../functional/membership.md). API: [membership.md](membership.md).

- `components/auth/register-steps.tsx` holds the step bodies shared by `RegisterForm` and `JoinWizard` (`AccountFields`, `DataFields`, `ConsentFields`, default values, field list).
- `lib/client/join.ts` (pure, tested): `resolveJoinSteps` (anonymous: cuenta, datos, consentimientos, pago; signed in: only the missing steps, computed with `pendingSteps`; `resume` = only `pago`), `initialJoinStep` (`?step=pago` only jumps when nothing is missing), `buildJoinBody` (anonymous = full body + ALTCHA; signed in = only missing birth date / guardian + consents), `joinNotice` (`account_exists`, `already_member` with links).
- `JoinWizard` loads `/api/me` (401 = anonymous, no redirect), `/api/me/profile`, `/api/me/consents` and best-effort `/api/me/membership`. Submit: `POST /api/membership/checkout` when `resume`, otherwise `POST /api/membership/join`, then `window.location.assign(checkoutUrl)`. After any call the CSRF token is reset (an anonymous join creates the session). On `payment_provider_unavailable` the wizard switches to checkout mode (data already saved). ALTCHA is mounted on the last step only when anonymous. No step is persisted in `sessionStorage` (the account exists after the first submit).
- Fee summary text in `FeeSummary` is a draft: `BORRADOR — pendiente de texto legal (U-11)`, shown in the page and in a code comment.
- `ThankYou` uses `lib/client/session-poll.ts` (`pollSessionStatus`: every 2 s up to 30 s; network errors and 5xx are retried, 401 redirects to login, 404 = unknown payment, abortable).
- `account/MembershipPanel` reads `GET /api/me/membership` (types and label maps in `lib/client/membership.ts`) and opens the Stripe portal with `POST /api/membership/portal`. `/cuenta` selects the tab from `#hash` or `?tab=` (`lib/client/account-tabs.ts`).
- `/hazte-socio*` is a personal path (`isPersonalPath`): no micro-cache, `private, no-store`, `noindex`.

## Blog and parents' guide

Both read Markdown from `content/` at request time (same `resolveContentDir()` as the block pages, so the web Docker image keeps working: `deploy/docker/web.Dockerfile` already copies the whole `content/` directory, no change needed). They are **not** Astro content collections: the site is `output: 'server'` and `content/` lives outside `web/` and is read at runtime until phase 3 moves it to the DB, so a small loader validated with zod is used instead. Frontmatter is parsed with `yaml` (pinned, `lib/frontmatter.ts`).

- **Blog** (`lib/blog.ts` pure, `lib/blog-content.ts` file access). `PostFrontmatter` (zod): `title`, `slug` (kebab-case, not `categoria`/`rss`), `date` (`YYYY-MM-DD` string), `category` (must exist in `content/blog/categories.json`), `excerpt`, optional `cover` (`/blog/<file>.webp`), `coverAlt`, `coverWidth`/`coverHeight` (default 1200x630), `draft` (default false; drafts are dropped by `validatePosts`), `placeholder` (default false; shows the banner). Invalid content throws (HTTP 500) so mistakes are noticed, duplicate slugs and unknown categories included. Posts sort newest first (ties by title). The category filter is the path `/blog/categoria/<slug>` because the micro-cache never stores query strings (D-022); `visibleCategories` hides empty categories and the route 404s for them. Post HTML goes through `renderMarkdown` (sanitised). `Base.astro` takes `ogType`/`articlePublished` (Open Graph `article`) and emits `og:type`, `og:url`, `og:locale` and an RSS `<link rel="alternate">` on every page. RSS (`pages/blog/rss.xml.ts`) is generated by `buildRss` (20 newest, absolute links from `PUBLIC_SITE_URL`); no `@astrojs/rss` dependency. The XML response is not HTML, so the micro-cache skips it and it carries `Cache-Control: public, max-age=600`.
- **Parents' guide** (`lib/guide.ts` pure, `lib/guide-content.ts`). `parseGuide` turns `## ` into blocks and `### ` into questions (fenced code is ignored; a question before any block gets an implicit block). Ids: `slugify` (NFD, accents stripped) + `uniqueSlug` over one set shared by blocks and questions, so collisions get `-2`, `-3`. The page renders the index, `<details id>` per question (`<h3>` inside `<summary>`) and a bundled script: opens and scrolls to the `#hash` target on load, `hashchange` and index clicks, shows the per-question "Copiar enlace" buttons (hidden without JS; clipboard API with an `execCommand` fallback; polite live-region message). Frontmatter: `title`, `description`, `placeholder`, `pdf`. The PDF link is shown only if `publicFileExists(pdf)` finds it in `dist/client` (or `public/` in dev) **at request time**; otherwise "PDF disponible próximamente".

## Layout and staging banner

`Base.astro` provides `lang="es"`, skip link, the header with the `SiteNav` island, the toast live region, and a footer with placeholder friends (WCA, AES, EuskalCubing, ACSC, AAS), Dona (toast) and legal links. No external fonts, CDNs, third-party requests or cookies.

### Header island (`components/SiteNav.tsx`)

- The header HTML is micro-cached and shared, so **nothing personal is rendered on the server**: `SiteNav` (`client:load`, receives only `currentPath`) server-renders the public items (menu data in `lib/client/menu.ts`: Inicio, Speedcubing, Liga AMS > Liga Familiares, Eventos, Contacto > Colaboración, Blog, Documentos) and, after hydration, reveals Galería (menu) and, in a **separate user area** (`.userbar`, a slim right-aligned band rendered by the same island above the brand/menu row, outside the `<nav>`; D-052), Acceder / Registro, Hazte socio, Mi cuenta (a dropdown: parent link `/cuenta`, items for the tabs and "Cerrar sesión") and Área socios from the visitor state. For the board, a padlock icon link `a.admin-lock` (`aria-label` "Panel de administración") to `/admin/` sits outside the user area, before the user area (desktop; on mobile the top row next to "Menú"), so it never crowds the other entries. Menu leaves may carry `onSelect` (an action instead of a page: the click is cancelled and the action runs; `href` is the no-JS fallback); "Cerrar sesión" uses it with `lib/client/sign-out.ts`, shared with Mi cuenta > Acceso. The island renders a fragment: `div.userbar[role=group][aria-label=Usuario]` + `nav[aria-label=Principal]`; the bar is placed first visually with `order: -1` (DOM order: brand, user area, menu), keeps a reserved min-height and a skeleton, and stays visible on mobile outside the "Menú" panel (the Área socios dropdown works there as on desktop, opening right-aligned).
- State (`lib/client/header-state.ts`): `resolveHeaderState` reads `sessionStorage` key `ams.header.v3` (`{state, panel, acting, wards, at}`; v3 added the child account a guardian acts on and whether the person has wards, see [guardianships](guardianships.md), TTL 3 minutes, guarded with try/catch; bump the version when the shape changes, v1 entries are ignored) or calls `GET /api/auth/session` first (always 200; `signedIn: false`, or a 401 from an older API, -> `anonymous`, stop; `showAdminPanel === true` -> Panel button, absent = false) and then, only when signed in, `GET /api/me/membership` (`isMember` -> `member`, otherwise `user`); both are cached together in one entry. Other failures of the session call are not cached and fall back to the signed-out view; a failing membership call shows a signed-in non-member, uncached. Cleared on login/logout/registration (`http.resetCsrf`), payment confirmation and cancel/reactivate. `visibilityFor(state, showAdminPanel)` maps state to visible items (`panel` only when signed in) (unknown shows none; the right corner reserves space with `min-width` and a skeleton to avoid layout shift; Galería appearing for members is the only shift, anonymous visitors never see it).
- The cache is cleared by `http.resetCsrf()` (called on login, logout and registration/join), by `ThankYou` once the payment confirms membership, and after cancel/reactivate.
- Dropdowns use the disclosure pattern: a toggle `<button aria-expanded aria-controls>` (a separate caret button next to the parent link where the parent has its own page), a `<ul>` of links, one open at a time; `dropdownKey()` (pure, tested) implements ArrowDown/ArrowUp/Home/End/Escape; closes on outside `pointerdown`, focus leaving the dropdown and Escape (focus returns to the toggle). Desktop also opens on hover (`@media (hover: hover)`). Below 56 rem a "Menú" button (`aria-expanded`, `aria-controls="nav-panel"`) toggles the panel; submenus are always expanded there. Without JS the panel is simply visible.
- Styles live in the global block of `Base.astro` (`.nav*`, `.userbar*`).

### Toast (`lib/client/toast.ts`)

`<div id="toast-region" role="status" aria-live="polite">` in `Base.astro`; a bundled script calls `installToastLinks()`, a delegated click listener for any element with `data-unavailable` (prevents navigation, shows "Esta página aún no está disponible" or the attribute value, removed after 4 s, one toast at a time). Works without React; `SiteNav` and the footer use it, and `cta`/`hero` links accept `"unavailable": true` in the content JSON (`href` stays as the no-JS fallback).

### Members area pages

Both `/area-socios/*` pages follow the `/cuenta` pattern (shell without personal data, island checks the session, 401 -> `/acceder?returnUrl=`). Pure helpers in `lib/client/membership.ts`: `cancelView` (`not_member` | `cancellable` | `scheduled` | `manual` from `isMember`, `cancelAtPeriodEnd`, `hasSubscription`), `groupDocuments` (Drive links first, then files), `isSafeLink`, `formatFileSize`. The cancel confirmation is a native `<dialog>`. New error codes in `errors.ts`: `members_only`, `no_subscription`, `already_cancelling`, `not_cancelling`.

## Placeholder markers

`lib/placeholders.ts` holds the two banner texts (`placeholder` = U-08, `draft` = U-11); `components/PlaceholderNotice.astro` renders them and the `notice` block wraps it for block pages. The list of placeholders is in [../functional/public-site.md](../functional/public-site.md).

## Add a page

1. Create `content/pages/<slug>.json` (`{ slug, title, description, ogImage?, blocks[] }`, see [content-blocks.md](content-blocks.md)).
2. Create `web/src/pages/<route>.astro` that calls `getPage('<slug>')` and renders `<PageRenderer blocks={page.blocks} />` inside `Base` (copy `index.astro`).
3. Add nav/links if needed.

`getPage` validates with zod and throws on invalid content; the slug must be kebab-case.

## SEO: metadata, JSON-LD, sitemap, robots

- **Per page** (`Base.astro`): `<title>`, canonical (`PUBLIC_SITE_URL` + path, no query), Open Graph (`og:title/type/url/locale`, plus description and image when given) and `<meta name="description">`. Every indexable page passes a description. The personal and transactional pages (`/acceder`, `/registro`, `/recuperar`, `/confirmar-correo`, `/cuenta*`, `/hazte-socio*`, `/area-socios/*`, `/cerrar-sesiones`, 404, 500) pass `noindex` and have no description by design. In staging every page is `noindex`.
- **JSON-LD `Organization`** on the home only (`Base` prop `jsonLd`; `organizationJsonLd()` in `lib/seo.ts`): name, url, email `contacto@speedcubingmadrid.org` and `sameAs` = the `social` array, now in `lib/site.ts` (shared with the footer). The block is `<script type="application/ld+json">`, a data block that is never executed, so CSP `script-src` does not apply and it needs no hash. Verified: `csp-check` and the E2E `consoleGuard` report nothing. `jsonLdScript()` escapes `<` so data can never close the tag.
- **`/sitemap.xml`** (`pages/sitemap.xml.ts`; pure `buildSitemap` + `sitemapEntries`): the static public pages (`STATIC_PATHS`: home, `/speedcubing`, `/eventos`, `/socios`, `/contacto`, `/documentos`, `/guia-padres`, `/blog`, four `/legal/*`), visible blog categories and every published post with `<lastmod>` = post date. Absolute URLs from `PUBLIC_SITE_URL`. A unit test asserts that no static path is personal (`isPersonalPath`) or under `/admin`. When adding a public page, add it to `STATIC_PATHS`.
- **`/robots.txt`** (`pages/robots.txt.ts`; pure `buildRobots`): production disallows `/admin/`, `/api/`, `/cuenta`, `/area-socios/`, `/hazte-socio`, `/acceder`, `/registro`, `/recuperar`, `/confirmar-correo`, `/cerrar-sesiones`, `/_internal/` and has a `Sitemap:` line. With `PUBLIC_MODE=staging` (read per request) it is just `Disallow: /`. robots.txt stops crawling and `noindex` stops indexing, so personal pages keep both.
- **Caddy and the micro-cache**: Caddy has no `/robots.txt` or `/sitemap.xml` route, so both reach the web container through the catch-all (in staging Caddy also adds `X-Robots-Tag: noindex, nofollow`). The micro-cache only stores `text/html` 200 responses, so neither is cached there; they carry `Cache-Control: public, max-age=600` like the RSS. No Caddy change is needed.
- Locally `PUBLIC_SITE_URL` is unset, so absolute URLs show `http://localhost:4321` (same as the RSS); set it in the real environments.

## Docker

`deploy/docker/web.Dockerfile` copies the build output and `content/` to `/app/content` (verified: the image serves `/` with 200). The loader looks in `CONTENT_DIR`, `../content`, `./content`, then relative to the module.

## Design system

The look **replicates the association's current site** (speedcubingmadrid.org) at the user's request (D-061): same layout, proportions and colours, rebuilt in our own CSS (no WordPress/theme CSS or class names, nothing loaded from the old site). Colours were read from the rendered old pages and darkened **only** where WCAG AA failed; every pair is asserted in `src/styles/tokens.test.ts`.

| Token | Value | Origin / change |
| --- | --- | --- |
| `--color-primary` | `#0076de` | old header button `#007ae5` (4.27:1) darkened to 4.5:1 with white; buttons, banners, current-page underline, focus ring |
| `--color-heading` | `#3c3950` | old headings and nav, as is |
| `--color-text` | `#46525e` | old body `#5f727f` darkened for comfortable reading |
| `--color-link` | `#a05e00` | old orange `#ff9900` is 2.1:1 on white; darkened to AA on white and grey |
| `--color-red-band` | `#ea1212` | old red section, as is (white text 4.57:1) |
| `--color-green-card` | `#4aaa00` | old competition cards, as is (dark text 6.6:1) |
| `--color-orange` | `#ff9900` | old buttons, as is (dark `#0a0a0a` text 9.3:1) |
| `--color-brown-band` | `#7f4c4c` | old CTA band (sampled), as is (white 7.9:1); heading `#ffa21a` on it is large text only (3:1 test) |
| `--color-dark` | `#0f2328` | old footer, as is |
| `--color-menu` | `#232235` | old mobile menu (dark) |
| `--color-brand`, `--cube-*` | logo colours | decorative (stripe above the footer, CSS cube in the CTA band) |

Typography: Montserrat for everything; base 15 px on phones rising to 16 px (`--text-base` is a `clamp()`), line-height 1.7; `h1`-`h3` Montserrat 700, uppercase with tracking as on the old site (rich-text `h2`-`h4` keep normal case for readability), fluid sizes `--text-xl` / `--text-2xl`. Radius 3 px (old site); container 1180 px.

Styles are split by topic and imported in `Base.astro`: `tokens.css` (tokens, reset, typography), `base.css` (containers, banners, buttons, cards, rich text), `blocks.css` (one section per content block), `chrome.css` (header, navigation, user bar, toast, footer), `forms.css` (forms, alerts, tabs, wizard steps; imported by the form islands). Block class names are the block API (`.hero`, `.cards-band`, `.comps`, `.cta-band`, `.faq`, `.doc-list`, `.text-image`); the JSON schemas did not change.

Composition, mapped from the old site onto our blocks:

- **Header** (white, sticky from 75 rem with a CSS-only scroll-driven shadow): from 80 rem **one row across the whole window** (the header ignores the content width): logo on the left, the uppercase 13 px navigation **centred on the window** (equal side columns; when the right block needs more room the menu moves left instead of overlapping) (current page = blue underline, dropdowns with a blue top border); on the right, in this order, the board's padlock button, Área socios or the blue "Hazte socio" button (never both), and Mi cuenta or Acceder / Registro. Between 75 and 80 rem the same entries use two rows (slim user area on top, menu and padlock below), because one row does not fit there. Measured on 2026-12-12 for visitor, user and member + board from 1100 to 1920 px: no overlap, no horizontal scroll (re-measured with the centred menu: centred exactly from 1600 px in every state; member + board moves it 23 px left at 1440 and 103 px at 1280; the user area never wraps: `.header-end .userbar__list { flex-wrap: nowrap }`). The padlock and the user area share a `.header-end` wrapper: `display: contents` below 80 rem (they stay separate grid items there), a flex block on wide screens. All entries share one rule (inline-flex, 44 px high, same padding), so plain links, parent links and dropdown toggles line up (fixes the misaligned "Speedcubing" entry). Below 75 rem: logo and "Menú" button on one row, the user area under it, and a dark menu panel (`--color-menu`) with expanded submenus.
- **Page title**: the first `h1` of a page (or PageRenderer's `.page-title`) is a full-width blue banner with a big white uppercase title (the old site shows a photo with a coloured overlay). Done with `box-shadow` + `clip-path`, so there is no horizontal scroll.
- **hero**: blue gradient band with a faint sticker grid, the logo, big white title, subtitle and an orange button. **cards**: red band, centred white uppercase titles with an orange rule and an orange "Saber más" button (the whole card is the link). **competitionList**: green cards. **cta**: brown band with a white notch, orange heading, white text, orange buttons, CSS cube at the left (desktop). **faq** and the contact FAQ: outlined boxes with a plus sign. **richText**, **textImage**, **team**, **sponsors**, **documentList** and the blog cards use white cards and orange accents.
- **Forms**: grey box with a dark border, white fields, dark buttons; error/success alerts use the AA-checked danger/success tokens.
- **Footer**: dark, cube stripe on top; "Asociaciones amigas" with the partner logos on white round tiles (each `target="_blank" rel="noopener noreferrer"`, the association name as the image `alt`), then three columns (copyright + Dona, legal links, social links) that stack on mobile. Social links are icon-only (white glyphs, 44 px targets, `aria-label` and `title` = network name) drawn by `components/SocialIcon.astro` as inline SVG at build time from `@fortawesome/free-brands-svg-icons` 7.3.1 (Font Awesome Free, icons CC BY 4.0; attribution in the component). No icon font and no external request.
- Accessibility: focus-visible rings on every control (white on dark backgrounds); `prefers-reduced-motion` removes hover lift and transitions; no horizontal scroll at 360/768/1280 px.

**Page images** (decorative backgrounds): the originals live in the git-ignored `initial-docs/imagenes/` (never commit from it). `web/scripts/page-images.mjs` writes WebP + JPEG fallback at 640 / 1280 / 1920 px wide (never upscaled; quality 70; EXIF and other metadata stripped) into `web/public/images/` as `<name>-<width>.webp|jpg` for `home` (group photo, hero), `speedcubing`, `contacto`, `blog`, `eventos` (banners) and `liga` (the Liga banner background, original `FondoTituloLigaAMSWeb-Alta.png` 2910 x 750, also at 2880 px, lossless WebP and 4:4:4 JPEG: the photos' lossy 4:2:0 encoding blurs its red/blue edges), plus the Liga crest as its own layer `liga-crest-320|640|1016.webp|png` (lossless, transparent, trimmed of its transparent margin, rendered from `initial-docs/LigaAMS/LogoLigaAMS.svg`). Regenerate from `web/`: `node scripts/page-images.mjs "../initial-docs/imagenes" "../initial-docs/LigaAMS/LogoLigaAMS.svg"`; `PAGE_IMAGES_ONLY=liga` regenerates only that one. `Banner.astro` takes optional content after the `<h1>` (the Liga crest). `components/BannerImage.astro` renders a `<picture>` (`aria-hidden`, empty alt, `object-fit: cover`, `object-position` 50% 30% in the hero so faces stay in frame at 360 px); `components/Banner.astro` wraps it with the page `<h1>` (used by `/contacto`, `/eventos`, the blog list and, through `PageRenderer`'s `banner` prop, `/speedcubing`); the hero block uses it for the home photo. A dark overlay (`--overlay-<name>` at `--overlay-alpha` 0.72, `base.css`) keeps the white title AA over any photo: `tokens.test.ts` composites each overlay over a pure white pixel and asserts 4.5:1. Banner height follows the old site (about 390 px on desktop, 208 px minimum on phones). Pages without a photo (legal, documents, forms) keep the plain blue title band.

## Brand

Source: the AMS logo (map of the Comunidad de Madrid made of Rubik's cube stickers, thick black outline, "AMS" lettering). Originals live in the git-ignored `initial-docs/brand/` and are never committed. The league logo (`LIGA AMS 2025 (1080 x 1350 px).png`, also in `initial-docs/LigaAMS/` with the banner background and the GAN logo) is the crest of the `/liga` banner.

**Palette** (sampled from the PNG with sharp: dominant opaque colours, bucketed and averaged):

| Sticker | Measured | Token | Use |
| --- | --- | --- | --- |
| Blue | `#294b97` | `--color-primary` (exact), `--cube-blue` | Links, buttons, focus ring, theme colour. 8.24:1 on white, 7.56:1 on surface; white on it 8.24:1 |
| Red | `#e0252a` | `--cube-red`; `--color-danger` `#c01f24` | Logo red is 4.70:1 on white but weaker on tinted backgrounds, so danger is darkened: 6.06:1 on white, 5.32:1 on `--color-danger-bg` |
| Green | `#3a9c46` | `--cube-green`; `--color-success` `#2b7a35` | Logo green is only 3.49:1 on white; success is darkened: 5.33:1 on white, 4.78:1 on `--color-success-bg` |
| Yellow | `#ddda47` | `--cube-yellow` | Decorative only; `--color-warning-bg` `#fff3c4` is a tint with `--color-warning-text` `#4a3b00` |
| Orange | `#eda93b` | `--cube-orange` | Decorative only |
| White | `#eeeeec` | `--cube-white` | Decorative only |
| Black | `#000000` | (`--color-text` stays `#1b1f24`) | Outline |

The `--cube-*` tokens and `--cube-stripe` (a six-colour gradient, used as a thin stripe above the footer) are **decorative**: never a text colour and never a background for text (yellow, orange and white fail against white text). `src/styles/tokens.test.ts` parses `tokens.css` and asserts WCAG AA (4.5:1) for every text/background pair in use (text, muted, primary, primary-contrast, warning, danger, success on bg/surface/tinted backgrounds), and that no stylesheet sets `color: var(--cube-*)`. When a component uses a new pair, add it to the `PAIRS` list in that test. The final values are confirmed with U-07 (D-060).

**Font:** Montserrat Variable, self-hosted via `@fontsource-variable/montserrat` 5.3.0 (pinned exactly in `web/` and `panel/`), used for **all** text (D-061). `src/styles/fonts.css` (and `panel/src/styles/fonts.css`) declares only the `latin` and `latin-ext` subsets (Spanish letters, accents, euro sign; 38 + 71 kB woff2, weights 100-900 in one variable file) pointing at the package files, so Vite bundles just those two into `/_astro/` (`/admin/assets/` for the panel) and the CSP `font-src 'self'` is unchanged. The package also ships cyrillic and vietnamese subsets, which are not imported. Panel: `fontFamily` and `headings.fontFamily` of the Mantine theme in `panel/src/main.tsx`.

**No layout shift while loading** (Lighthouse on staging, 2026-12-10: mobile CLS 0.46-0.49 on every page, now 0). Lighthouse 13.6.0 on staging after the fix (`0c0cbd5`, 6 pages): performance desktop 100, mobile 91-100 (LCP 1.1-3.5 s, the banner photo on simulated slow 4G); accessibility 100; best practices 96 (only the `/api/me` 401 console error); SEO 61-69 only because staging is `noindex` (and the noindex pages have no description by design).

- `Base.astro` preloads the `latin` woff2 (`?url` import of the same package file, so Vite emits one asset) and `fonts.css` declares **"Montserrat Fallback"**: local Arial/Arimo/Liberation Sans with `size-adjust: 111.51%`, `ascent-override: 86.99%`, `descent-override: 22.42%`, measured in Edge against Montserrat weight 400. It sits second in `--font-sans` / `--font-heading`, so the swap keeps line widths and heights.
- The main cause was the mobile menu: without JavaScript the panel is shown open (no-JS fallback), and it folded only when the `SiteNav` island hydrated, moving the whole page. A one-line inline script in `<head>` (`src/lib/js-class.mjs`) adds `class="js"` to `<html>` before the first paint; `chrome.css` folds the panel and shows the burger under `:is(.js, .nav--js)`. Its SHA-256 is added to the CSP in `astro.config.mjs` (`scriptDirective.hashes`), because Astro does not hash `is:inline` scripts.
- Submenu ids come from `navId()` (`src/lib/client/nav-id.ts`): ASCII lowercase words joined by `-` ("Liga AMS" → `nav-liga-ams`). The old `/s+/g` (missing backslash) left a space in the id, so `aria-controls` pointed at two ids.
- Submenu caret buttons are at least 24 px wide (WCAG 2.5.8 target size).

**Generated assets** (`public/brand/`, committed): `logo-104.png` / `logo-208.png` (header, 1x/2x, displayed 52x56), `logo-512.png` (JSON-LD `Organization.logo`), `favicon.ico` (16/32/48), `favicon-32.png`, `favicon-48.png`, `apple-touch-icon.png` (180, white), `icon-192.png`, `icon-512.png`, `og-default.png` (1200x630: logo centred on white with the six-sticker stripe). Icons use the map **without** the "AMS" lettering (too detailed at 16-32 px): the script erases the lettering with a polygon mask, trims and pads to a square. Palette PNG is smaller than WebP at these sizes, so no WebP is generated. Regenerate (from `web/`; sharp is a pinned devDependency):

```bash
node scripts/brand-assets.mjs "../initial-docs/brand/Logo AMS 2024 - Color-cropped.png"   # optional 2nd arg: output dir
```

Wiring: `Base.astro` has the favicon/apple-touch/manifest/theme-color links (`#0076de`), the default `og:image` (`DEFAULT_OG_IMAGE` in `lib/site.ts`; pages can override with `ogImage`) and `twitter:card`; the header shows **only the logo**: an `<a href="/" aria-label="Inicio — Asociación Madrileña de Speedcubing">` around an `<img alt="">` (the link's label is the accessible name, D-061). `public/site.webmanifest` is minimal (name, icons, theme colour). The panel has its own copy of the favicon and header logo in `panel/src/brand/` (imported through Vite so they are hashed under `/admin/assets/`, which is what the Caddyfile serves as files; copy them again if the script output changes) and a Mantine theme `ams` (logo blue as shade 6) in `panel/src/main.tsx`.

**Partner logos** (footer): originals (125x125 RGBA PNG: `AAS`, `ACSC`, `AES`, `EC`, `WCA`) live in the git-ignored `initial-docs/asociaciones/` and are never committed. `web/scripts/partner-logos.mjs` writes optimized 128x128 palette PNGs with transparency kept to `web/public/brand/partners/` (`aas`, `acsc`, `aes`, `euskalcubing`, `wca`; 2-6 kB each, shown at 64 css px = 2x). Square logos that would touch the round tile are scaled down inside the canvas by the `SCALE` map in the script (AAS at 0.8). The mapping to links is `friends[]` in `src/lib/site.ts` (`logo` field). Regenerate from `web/`:

```bash
node scripts/partner-logos.mjs "../initial-docs/asociaciones"   # optional 2nd arg: output dir
```

Closed 2026-12-14 (B3): the board accepts the current PNG logo (no vector version exists; the 512 px PNG is sharp at every size the web uses) and confirms the colours. The partner logos are in the footer since D-061. A vector logo would only matter for print, which is outside this project. The logo blue is no longer the UI primary (see Design system); it stays as `--color-brand` / `--cube-blue`.

## Cookie notice

`components/CookieNotice.astro` (in `Base.astro`) renders a `hidden` fixed bar; `lib/client/cookie-notice.ts` shows it unless `localStorage["ams-cookie-notice"] === "1"` and stores that value on "Entendido". Storage errors (private mode, blocked site data) only mean the notice shows again. No inline script (CSP): the script is bundled by Astro. The e2e config starts every test with the key set; `01-public-site` checks the notice with an empty storage state.
