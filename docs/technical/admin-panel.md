# Admin panel (`panel/`)

React single-page app for the board, served under `/admin/`. Talks only to `/api/admin/**` (and `/api/admin/csrf`). User-facing text is Spanish. Functional side: [admin panel](../functional/admin-panel.md). Auth and endpoints: [admin auth](admin-auth.md), [membership admin](membership-admin.md).

## Stack

Vite 8 + React 19 + TypeScript (strict), Mantine 9 (`core`, `hooks`, `notifications`), TanStack Query 5, react-router 8 (`BrowserRouter basename="/admin"`), react-hook-form + zod 4. Versions are pinned exactly in `panel/package.json`. Dates use native `<input type="date">` (no `@mantine/dates`, no dayjs).

| Script | What |
| --- | --- |
| `npm run dev` | Vite dev server on `/admin/`; `/api` is proxied to `API_PROXY_TARGET` (default `https://localhost`, i.e. the compose stack) |
| `npm run lint` / `typecheck` / `test` / `build` | ESLint (+ react-hooks), `tsc --noEmit`, vitest, typecheck + `vite build` |
| `npm run gen:api` | Regenerates `src/api/schema.gen.ts` from `openapi/v1.json` (`openapi-typescript` 7.13.0, types only) |
| `npm run check:api` | Regenerates into a temp file and fails if it differs from the committed `schema.gen.ts` (`scripts/check-api.mjs`) |

CI job `panel` mirrors the `web` job (see [CI/CD](ci-cd.md)).

## Serving

The build is **not** served by the API. It is baked into the Caddy image (`deploy/docker/caddy.Dockerfile`: Node build stage, a stage that builds the Caddy binary with patched Go dependencies, see [CI/CD](ci-cd.md), then `caddy:2` with that binary and the build copied to `/srv/admin`). `deploy/Caddyfile`:

- `/admin/hangfire*` stays on the API (board role, Hangfire dashboard).
- `/admin/assets/*` (hashed files): `Cache-Control: public, max-age=31536000, immutable`.
- Any other `/admin` or `/admin/*`: SPA fallback to `/admin/index.html`, `Cache-Control: no-store`.
- Everything under `/admin/*` carries `X-Robots-Tag: noindex, nofollow`; `index.html` also has `<meta name="robots" content="noindex, nofollow">`.

`docker-compose.yml` uses image `ghcr.io/speedcubingmadrid/ams-caddy` (built and pushed by `deploy.yml` with the commit SHA as tag, see [ci-cd](ci-cd.md#deploy)); the dev override builds it locally (`ams-caddy:dev`). The web micro-cache never stores `/admin*` paths. Reason for choosing Caddy over `wwwroot/admin`: no API code or middleware to maintain, and the panel can be rebuilt without touching the API image.

## Structure

| Path | Content |
| --- | --- |
| `src/api/http.ts` | Fetch wrapper: JSON, ProblemDetails (`code`), CSRF header from `GET /api/admin/csrf` with one automatic refresh on `csrf_invalid`, blob download for the export, `postForm` (multipart upload; no JSON content type, same CSRF handling), `delete`, 401 callback |
| `src/api/schema.gen.ts` | **Generated**, committed, excluded from ESLint. Never edit by hand |
| `src/api/types.ts` | Aliases of `components["schemas"][...]`. Hand-written only where OpenAPI cannot say it: the `AdminRole` / `DocumentCategory` unions, `audit.data` as an object, and the UI-only `MemberFilters` (each has a comment) |
| `src/api/client.ts` | Shared `QueryClient`, `useMe`, `logout` and one hook per endpoint |
| `src/lib/` | `format.ts` (Spanish dates, money, labels), `schemas.ts` (zod forms), `documents.ts` (document categories, sizes, file checks, upload form, Drive link checks), `errors.ts` (code to Spanish message) |
| `src/components/` | `Layout` (menu by role), `dialogs` (`ConfirmDialog`, `ReasonDialog`), `SensitiveField`, `common` (`ErrorBoundary`, `Pager`, `Loading`, `ErrorNotice`) |
| `src/pages/` | `HomePage`, `PeoplePage`, `MembersPage`, `FilePage` (+ `file/PersonSection`, `MembershipSection`, `MemberActions`), `ExportPage`, `DocumentsPage` |

## Behaviour

- **Gate**: `GET /api/admin/me`. 401 shows the login screen with "Entrar (desarrollo)" (link to `/api/dev/admin-login`) and a note that Google login comes later. Any later 401 from another call drops the session in the query cache and shows the gate with "Tu sesión ha caducado" (30 min idle / 8 h absolute limits are enforced by the API). `/me` is refetched on window focus, not on a timer, so the panel itself does not keep an idle session alive.
- **Menu by role**: `board` sees Inicio, Personas, Socios, Documentos de socios, Exportar, Informe de IVA, Liga (a group that opens Gestionar, Familiares and Socios sin WCA (`/liga/sin-wca`); `MenuItem` with `children`, Mantine nested `NavLink`, open when one of its pages is current), Galerías (`/galerias`, `/galerias/:id`), Privacidad, Registros legales, Sistema; `content_editor` sees Inicio (a notice with a link to the galleries) and Galerías only (editors never see member data). See [galleries](galleries.md). The current page is highlighted (`isActive`: the longest matching link wins, so `/liga/familiares` is not also "Gestionar"; the links are plain router `Link`s with `aria-current="page"` set from the same rule, because the router `NavLink` marks every prefix).
- **Screens**: Inicio (dashboard cards and **Pendientes**: `GET /api/admin/dashboard` for the deletion count and `GET /api/admin/pendings` for the rest, `api/pendings.ts`, texts in `lib/pendings.ts`; see [identity admin](identity.md#panel-home-pendings)), Personas (search, 300 ms debounce, 50 per page), Socios (filters: text, state, origin, minor, joined from/to; server paging), Ficha (identity part with edit of names and WCA ID, "Seguridad de la cuenta" (state of 2FA, lockout and sessions with three board actions: restablecer verificación en dos pasos, desbloquear cuenta, cerrar todas las sesiones; `pages/file/SecuritySection.tsx`, client `api/security.ts`, pure helpers `lib/security.ts`; each uses `ReasonDialog` from `components/dialogs.tsx`, which takes an optional `confirmText` (typed user name) and `warning`; API side in [identity.md](identity.md#board-side-account-security-actions-m5)), membership part with periods, payments, consents, subscription), Exportar, Informe de IVA (`/informe-iva`, see [membership admin](membership-admin.md#vat-report)), Liga AMS (`/liga`, `/liga/:id`, see [league](league.md#panel-api)), Familiares (`/liga/familiares`, `/liga/familiares/:id`: inbox and request card with the WCA profile; WCA results formatted by `formatWcaResult` in `lib/league.ts`; the home lists the pending ones; see [league](league.md#familiares-requests)).
- **Sensitive data** (`SensitiveField`): masked until the admin gives a reason (3-200 characters, `ReasonDialog`); the API logs the access; the value hides again after 30 s. Used for birth date, NIF, phone and guardian.
- **Mutations**: edit person (sends `version`; 409 `concurrency_conflict` shows "otra persona ha modificado este registro"), historical "member since" (reason + version), manual membership, termination (always behind a `ConfirmDialog`), resend welcome, export. After each mutation the affected queries are invalidated.
- Errors are shown with Spanish messages from `lib/errors.ts`; an `ErrorBoundary` wraps the app.

- **Documentos de socios** (`/documentos-socios`, board): `DriveLinksCard` on top (Google Drive links: add form, table, edit modal, delete confirmation; `isDriveUrl` and `linkSchema` in `lib/documents.ts` mirror the API check), then the documents list, upload form (title, category, document date, file with early client checks of size and extension, the API re-checks the bytes), edit modal (no file change), delete behind a `ConfirmDialog`. API: [member-documents](member-documents.md).

## API types (generated from OpenAPI)

The panel never hand-writes DTOs. The chain is: API endpoint metadata (`Produces<T>`, `ProducesProblem`, `Accepts<T>`) -> `/openapi/v1.json` -> snapshot `panel/openapi/v1.json` -> `src/api/schema.gen.ts`. `http.ts` (CSRF, re-auth) stays hand-written; only types are generated (D-059).

After changing an admin endpoint or DTO:

1. `UPDATE_OPENAPI_SNAPSHOT=1 dotnet test tests/Ams.Api.IntegrationTests --filter OpenApiSnapshotTests` rewrites `panel/openapi/v1.json`.
2. `npm run gen:api` in `panel/` rewrites `src/api/schema.gen.ts`.
3. Fix any type errors in the panel; commit snapshot and generated file together with the API change.

Guards: the integration test `OpenApiSnapshotTests` fails when the served document (normalised: `servers` removed, keys sorted, LF) differs from the snapshot, so the API cannot change silently; `npm run check:api` fails (locally and in the CI `panel` job) when `schema.gen.ts` does not match the snapshot. New admin endpoints must declare their response types, otherwise the document has no schema for them.

## Tests

vitest (no DOM): HTTP client (CSRF, refresh, 401 callback, ProblemDetails code, download, multipart and delete), document helpers, formatting helpers, zod schemas, error messages.

## Open points

- No component tests (jsdom) yet; screens are verified manually against the dev stack.
- `stripeAction` of the termination form is sent as `cancel` or `none`; export column ids are the camelCase names of the list items plus `nif` and `phone`. Both are assumptions to confirm against [membership admin](membership-admin.md).
- M2.9: Google sign-in replaces the development login; `POST /api/admin/reauth` then returns `{ redirectUrl }` (the modal and retry already handle it).

## Re-authentication, logout, Sistema and Historial

- **Reauth** (`src/api/reauth.ts`, `components/ReauthModal.tsx`): `createHttpClient(fetch, onUnauthorized, onReauthRequired)`. On 403 `reauth_required` the client awaits `reauth.request()`, which opens the modal; "Continuar" posts `/api/admin/reauth`: `{status:"ok"}` resolves the request and the original call is sent again once (a second `reauth_required` is an error); `{redirectUrl}` navigates to it (Google, M2.9); "Cancelar" rejects with the original error (message "Hace falta confirmar tu identidad..."). Concurrent sensitive calls share one modal. Because the logic lives in the HTTP client, every sensitive call (reveal, export, future ones) benefits without extra code. The CSRF token is unaffected by re-authentication (`auth_time` is not a claim).
- **Logout** (`performLogout` in `api/client.ts`): after `POST /api/admin/logout` (204 or 401) the `me` query is set to `null` (the mounted `useMe` observer re-renders the login gate), the other queries are removed and the router goes to `/`. Calling `queryClient.clear()` first was the cause of the "Salir does nothing" bug: it detached the observer from the cache entry, so the later `setQueryData` was never rendered. Other errors keep the session and show a notification.
- **Sistema** (`pages/SystemPage.tsx`, `GET /api/admin/system`) and the **Historial** tab (`pages/file/HistorySection.tsx`, `GET /api/admin/people/{id}/history`): see [admin auth](admin-auth.md#system-and-history-endpoints).
- **Privacidad** (`pages/PrivacyPage.tsx`, `api/privacy.ts`, `lib/privacy.ts`): `GET /api/admin/deletion-requests`, `.../{id}` (reason, logged), `POST .../{id}/resolve` and `POST /api/admin/privacy/accounts/{id}/erase` (typed user-name confirmation, `reauth_required` handled by the global modal). See [data protection](data-protection.md). The erase dialog is `components/EraseAccountModal.tsx`, shared with the **"Borrar cuenta"** section at the end of the person file (`pages/file/EraseSection.tsx`, disabled for the admin's own linked account): the same endpoint, no deletion request needed. After erasing, the person's cached file is dropped and the panel goes back to Personas.
- Tests: `api/reauth.test.ts` (retry flow wired to the real HTTP client), `api/logout.test.ts`.

## Web roles section

`panel/src/pages/file/RolesSection.tsx` (inside the Ficha tab) edits the web roles of the person with `useUpdatePersonRoles` (`PUT /api/admin/people/{id}/roles`, same CSRF and reauth-aware client). Pure helpers (`WEB_ROLES`, `roleLabel`, `toggleRole`, `sameRoles`) live in `panel/src/lib/roles.ts` with tests; the People list shows `roles` as chips. See [identity.md](identity.md#web-roles-identityaccount_roles).
