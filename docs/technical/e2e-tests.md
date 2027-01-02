# End-to-end tests (`e2e/`)

Playwright suite (TypeScript) that drives the **already running local Docker stack** in a real browser: public site, registration, join flow against the Stripe simulator, members area, admin panel and account security. It proves the MVP acceptance rows marked "E2E" in [acceptance.md](acceptance.md). Unit and integration tests are separate (see [local-development](local-development.md), [coverage](coverage.md)).

## Prerequisites

| Need | Detail |
| --- | --- |
| Running stack | `docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.dev.yml up --build` (see [local-development](local-development.md)). The suite never starts, rebuilds or stops containers; `global-setup.ts` fails fast if `https://localhost/health` or Mailpit do not answer. |
| Dev switches | The dev override already sets `Stripe__Simulator=true`, `AdminAuth__DevLogin=true`, `App__Mode=Staging` and mail to Mailpit. **Never point the suite at a deployed environment**: it uses the dev admin login and the simulator. |
| Browser | The installed **Microsoft Edge** (`channel: 'msedge'`); no Playwright browser download. Set `E2E_BROWSER=chrome` (any channel name) if Edge is not installed, or `E2E_BROWSER=chromium` for the Chromium of Playwright (what CI uses). |
| Node | 24 (like `web/` and `panel/`). `cd e2e && npm ci`. `@playwright/test` is pinned to an exact version (1.65.0, published 2026-11-05) like every other dependency. |
| Mailpit | http://localhost:8025 (`E2E_MAILPIT_URL` to override). Mail is read through `/api/v1/search` and `/api/v1/message/{id}`. |

## Running

```bash
cd e2e
npm test            # everything (49 tests, about 12 minutes, see "Pacing")
npm run test:smoke  # the @smoke subset
npm run lint
npm run typecheck
npx playwright test tests/05-admin.spec.ts   # one area
npx playwright show-report                   # HTML report of the last run
```

Environment variables: `E2E_BASE_URL` (default `https://localhost`), `E2E_MAILPIT_URL`, `E2E_WORKERS` (default 1), `CI` (enables one retry). The browser ignores HTTPS errors because Caddy uses its internal CA.

Every test uses its own accounts (`e2e-<timestamp>-<run>-<tag><n>@example.com`; the staging allow-list only mails `@example.com`, `@example.org` and `@test.local`). Nothing is cleaned up: the local database accumulates `e2e-*` people, which is harmless and removed by `down -v`. Retries are off locally on purpose: a failure is a bug in the test or the app, not noise.

## Pacing: server-side limits the tests must respect

The stack is shared and its limits cannot be changed from the tests, so the suite paces itself (`helpers/throttle.ts`, `global-setup.ts`, the `rateGuard` fixture):

- **`auth-ip`**: 20 requests per minute per client IP on `/api/auth/*`, `/api/altcha/challenge` and `POST /api/membership/register` (`Identity:RateLimits:AuthIpPerMinute`). Each test waits until the last minute has room for it, and `global-setup.ts` waits for the window left by the previous run to expire (it stores the end time in `e2e/.last-run`, git-ignored). This is why the whole suite takes minutes although each test needs seconds. To go faster locally, raise the limit in your own override (`Identity__RateLimits__AuthIpPerMinute=1000`) and restart the stack yourself. A **retry** (CI retries once) starts in a fresh worker that does not know the failed attempt's requests, so `rateGuard` first waits one full minute (`awaitFreshAuthWindow`, added to that test's timeout). The header calls `/api/auth/session`, so every page load counts too; `10-guardians` has a 180 s timeout because its tests wait for budget on purpose.
- **`membership-join`**: 5 **anonymous** `POST /api/membership/join` per hour per IP (`Membership__Join__RateLimitPerHour`). The suite makes 2 per run (new adult, existing e-mail). The minors and the resume case use signed-in accounts, whose limit is per account. When the hourly budget is gone the two anonymous tests are **skipped** with an explicit reason (never failed); raise the value in the dev override to run them more often.
- ALTCHA is solved by the real in-browser widget in the form tests; helpers that create accounts through the API solve it in Node (same SHA-256 proof of work).

## Layout

| Path | Content |
| --- | --- |
| `playwright.config.ts` | `baseURL`, Edge channel, 1 worker, files and tests in order, retries 0 (1 in CI), traces and screenshots on failure |
| `global-setup.ts`, `global-teardown.ts` | Stack/Mailpit reachability, rate-window wait between runs |
| `helpers/fixtures.ts` | `test` with two automatic fixtures: `consoleGuard` (fails any test whose pages log a **Content Security Policy** violation, `console` and `pageerror`) and `rateGuard` |
| `helpers/mailpit.ts` | Mailpit client: `waitForMail`, `waitForMailContaining`, `countMails`, `linkIn` (polling, no fixed sleeps) |
| `helpers/accounts.ts` | API setup (register, confirm through the mailed link, login, CSRF header) and `loginViaUi` |
| `helpers/forms.ts`, `helpers/join.ts` | Wizard step fillers (`/registro`, `/hazte-socio`), ALTCHA wait, payment submit |
| `helpers/simulator.ts`, `helpers/members.ts` | Checkout/portal simulator pages; `becomeMember` (account + checkout + pay) |
| `helpers/admin.ts` | Dev admin login through the real form |
| `helpers/totp.ts` | RFC 6238 TOTP (HMAC-SHA1, 30 s, 6 digits) with a tiny base32 decoder, no package |
| `helpers/twofactor.ts` | `enableTwoFactorViaUi`: turns on 2FA of the signed-in member in Mi cuenta > Acceso and returns the secret |
| `helpers/throttle.ts`, `altcha.ts`, `env.ts`, `names.ts` | Pacing, Node ALTCHA solver, constants/unique e-mails, letters-only unique names |

## What each spec covers

| Spec | Scenarios |
| --- | --- |
| `01-public-site` | Home; main menu order exactly as D-049 (Inicio, Speedcubing, Liga AMS > Liga Familiares, Eventos, Contacto > Colaboración, Blog, Documentos) and Galería hidden; user bar Acceder / Registro + Hazte socio; toast "Esta página aún no está disponible" on Colaboración and Dona; Liga AMS and Liga Familiares open from the menu (reglamento link, 404 for an unknown season); static pages; `/blog` and a post; `/guia-padres#...` deep link opens the question; `/socios`; 404 page; `/admin` noindex and gate. CSP guard on all. |
| `02-register-login` | Register in 3 steps (ALTCHA by the widget) -> confirm by the Mailpit link -> login -> `/cuenta` without alert; existing e-mail shows the same "Revisa tu correo" (and the owner gets "Ya tienes una cuenta"); wrong password and unknown e-mail give the same message; logout; incomplete profile: alert in `/cuenta` -> `/cuenta/completar` -> birth date -> consents; confirmation link single use. |
| `03-join` | Anonymous new adult: simulator "Pago rechazado", then "Pagar" -> `/hazte-socio/gracias` "¡Ya eres socio!" -> user bar "Área socios" + Galería; welcome mail exactly once; existing e-mail -> "ya tienes cuenta" (409, no checkout); guardian block for 16 / 13 / adult and future date (UI only); signed-in 16-year-old (guardian required, guardian also mailed) and 14-year-old; simulator "Cancelar" returns to the payment step, "Terminar el pago" resumes the same open checkout; a member opening `/hazte-socio` is told they already are one. |
| `04-members-area` | Non-member sees nothing to cancel; Galería: a non-member is invited to join, a member reaches `/galerias` from the menu (nothing published in the dev stack) and an unknown gallery says so; Mi cuenta > Liga for an account without WCA ID (and its Familiares section, which explains the WCA ID is needed); cancel dialog ("No, volver" does nothing) -> "baja programada" -> "Mantener mi cuota"; exactly one "baja programada" and one "cuota sigue activa" mail; `/cuenta` Socio tab state and receipt; "Gestionar pago" opens the portal simulator (schedule/undo cancellation, failed renewal -> "Pago pendiente", renewal -> second receipt). |
| `05-admin` | Dev login (board) -> Inicio cards and the Pendientes sections; Personas search with accents and no accents; Ficha; reveal of the birth date with a reason (validation, masking, re-hide) and the **Historial** row without the value; manual membership for a non-member; immediate termination behind the confirm dialog; CSV export download; Informe de IVA (whole-year totals and CSV download); Liga → Gestionar (create a season with an X out of range and then valid, edit it while in preparation, back to the list, then Liga → Familiares and Liga → Socios sin WCA; Galerías with the "falta configurar" notice and "Nueva galería" disabled, as the dev stack has no Drive folder); "Salir" returns to the gate; `content_editor` sees only Inicio and Galerías, no member screens, and gets 403 from `/api/admin/members`, `/people`, `/dashboard`, `/pendings`, `/reports/vat`; anonymous gets 401; board sign-in gives the matching member the "Admin" button, content editors and plain members do not (D-053/D-054). |
| `06-security` | 2FA: enable in Mi cuenta > Acceso with the shown secret (password asked, wrong code refused, TOTP computed in the test), 10 recovery codes shown once; login requires the code; recovery code works once; "Cerrar todas las sesiones" from the new-device mail (GET changes nothing, POST closes both sessions, token single use); password change ends other sessions and mails the same link. |
| `07-quality` | **axe** (`@axe-core/playwright` 4.14.0, WCAG 2 A/AA + 2.1 A/AA tags): no serious or critical violations on the public pages, a blog post, `/acceder`, `/registro` and the signed-in `/cuenta`; **third parties**: every request on the public and form pages stays on the site origin; **cookies**: zero cookies after visiting the public pages and after the anonymous form pages (the antiforgery cookie is only issued on submit, so there is no exception); web storage: nothing in `localStorage`, and in `sessionStorage` only the header visitor-state cache `ams.header.v3` (tab-scoped, never sent); **SEO endpoints**: `/robots.txt`, `/sitemap.xml` (no personal path) and the home Organization JSON-LD; **responsive**: no horizontal scroll (`scrollWidth <= clientWidth`) on nine pages at 360, 768 and 1280 px, burger visible at 360 and hidden at 1280. |
| `08-admin-security` | Board-only "Seguridad de la cuenta" on the person file (A7, D-058); every test creates its own member and signs the board in through the dev login in a separate browser context. **Reset 2FA** `@smoke`: the member enables 2FA, the file shows "Activada (10 códigos de recuperación)", the dialog shows the identity warning, a wrong user name keeps "Restablecer" disabled, the right one plus a reason succeeds, the state turns "Desactivada", the mail "Verificación en dos pasos desactivada en tu cuenta de AMS" reaches the member, their old session is 401, they sign in with the password alone, and the action is in **Historial** with its reason and the admin e-mail. **Close sessions**: reason validation, "Sesiones cerradas.", button disabled, the member's next `/cuenta` load goes to `/acceder`. **Unlock**: 5 wrong passwords (ALTCHA solved in Node from the 4th, as the API demands) lock the account, the file shows "Sí, hasta las ...", "Desbloquear cuenta" clears it and the member signs in (the login form still asks for ALTCHA, because the in-memory failure counter of IP + e-mail is not cleared by the unlock). This test needs about 15 `auth-ip` requests, so it can take a minute or two of pacing (timeout 180 s). Not covered: the re-auth modal (the dev login is always recent; unit-tested in `panel/src/api/reauth.test.ts`). |
| `09-wca` | WCA account through the local WCA simulator (`Wca__OAuth__Simulator=true` in the dev compose). **Sign-up**: "Entrar con la WCA" on `/acceder`, the simulator page, `/registro?wca=1` with the name prefilled and no password field, data + consents, "Crear cuenta" without ALTCHA, confirm by Mailpit, enter again with the WCA (the header shows "Mi cuenta" at once) and see "Tu cuenta está vinculada a la cuenta de la WCA", no password form and "no se puede desvincular". **Link + unlink** (timeout 180 s, paced for `auth-ip`): a complete password account opens the notice, types the password, "Ir a la WCA para vincular", authorises, confirms the name and WCA ID in "¿Es esta tu cuenta de la WCA?", sees "Has vinculado tu cuenta de la WCA." and the WCA ID linking to the WCA profile, gets the mail, the password then fails with the WCA hint; it enters with the WCA again, unlinks with a new password ("Has desvinculado la WCA.", the password forms are back, mail) and signs in with the new password. **WCA ID in the login field** goes to the simulator. |
| `10-guardians` | Guardianships. **Add a child, act, second guardian** (smoke): two adults are created before anyone signs in; the parent ticks "Tengo hijos" in Mi cuenta > Datos (the Hijos y tutores tab only appears then), adds a 10-year-old, enters its account (banner, header "Cuenta de *X*", no Acceso tab; in Datos no "Tengo hijos" and no data export), invites the other adult, who accepts from the `/tutela` mail link in a second browser; the parent gets "Hay un nuevo tutor..." and goes back to the own account. **Own access**: the parent sends the `/acceso-propio` link to the child, who chooses a password in a second browser and lands in its own account. **Hacerle socio**: from the list of children Hazte socio opens in the child's account ("Estás haciendo socio a *X*", guardian name pre-filled); "Volver a mi cuenta" returns to the list, and Hazte socio is then for oneself with no choice. Second browsers record their `auth-ip` requests and wait for budget. |

## Mapping to the MVP acceptance checklist

| Checklist row (M6 checklist in the development guide, [acceptance.md](acceptance.md)) | E2E evidence |
| --- | --- |
| Join without account, with account, 14 and 16 (success, decline) | `03-join` (decline in the new-adult test; 3DS: gap below) |
| Cancel at period end, reactivation | `04-members-area` |
| Renewal, failed payment (simulator only) | `04-members-area` portal test |
| Public list | `01-public-site` (`/socios` renders); totals and exclusions are integration-tested |
| Editor / role-less user cannot reach `/admin` or `/api/admin`; sensitive views logged | `05-admin` |
| E-mail login, 2FA, session control | `02-register-login`, `06-security`, `08-admin-security` (board side) |
| WCA sign-in, sign-up, link, unlink | `09-wca` |
| Children and guardians (add, act, invite, accept, own access) | `10-guardians` |
| Duplicate / out-of-order events, SPF/DKIM/DMARC, backup restore | not E2E (integration tests, M6.3, M6.5) |

The spec names in acceptance.md (`public`, `register`, `join`, `members-area`, `admin`, `security`, `quality`) correspond to the numbered files here.

## Known gaps and findings

- **Real Stripe is not exercised**: no real Checkout, 3DS, test clocks or Stripe-signed webhooks (blocked by U-04, no Stripe account). The simulator runs the same webhook handlers in-process, so these tests prove our flow, not Stripe's behaviour. Re-run the join and cancel specs against Stripe test mode once U-04 is solved (the simulator helpers would be replaced by Stripe's hosted pages).
- No Gmail/Outlook deliverability (M6.3), no visual regression, no Lighthouse run (axe and the responsive checks cover accessibility and mobile layout; only serious and critical axe findings fail the run).
- Mail is only read for confirmation, welcome, cancellation, new-device, password-changed and 2FA-reset messages.
- Fixed 2026-11-21: block pages without a hero block (`/speedcubing`, `/documentos`, `/legal/*`) now render the page title as their single `<h1>` (`PageRenderer` `title` prop).
- The anonymous join and the `auth-ip` limits make the suite slow by design (see Pacing).

## CI

`.github/workflows/e2e.yml` (details in [ci-cd.md](ci-cd.md#e2e-workflow-githubworkflowse2eyml)): builds the compose stack in dev mode on `ubuntu-latest` with a generated throw-away `.env`, waits for `/health/ready` and Mailpit, and runs the **smoke** subset on pull requests and the **full** suite nightly or on manual dispatch. The browser comes from `E2E_BROWSER`: unset = installed Edge (`msedge`, local default); `chromium` = the Chromium of Playwright (CI installs it with `npx playwright install --with-deps chromium`); any other value is passed as a `channel` (`chrome`, ...). HTTPS errors are ignored (Caddy internal CA). The Playwright report and traces are uploaded when a run fails. The rate limits are not raised in CI, so the full run takes about ten minutes. Not yet exercised on GitHub.
