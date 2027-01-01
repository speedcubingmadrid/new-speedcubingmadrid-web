# Security

Status of the M5 security checklist (reference: OWASP ASVS level 2) and how the application, CI and monitoring layers are built. Account security is described in [identity](identity.md) and [admin-auth](admin-auth.md); personal data in [data-protection](data-protection.md); incidents in [incident-response](incident-response.md); pipelines in [ci-cd](ci-cd.md).

## HTTP security headers

Three layers, each owning the headers of what it serves, so nothing is set twice (verified with a throwaway Caddy in front of the built web server and a stub API: one value per header).

| Header | Value | Set by |
| --- | --- | --- |
| `Strict-Transport-Security` | `max-age=31536000` | Caddy (all responses) |
| `X-Content-Type-Options` | `nosniff` | Caddy; the API also sets it |
| `X-Frame-Options` | `DENY` | Caddy |
| `Referrer-Policy` | `strict-origin-when-cross-origin` (API: `no-referrer`) | Caddy; API |
| `Permissions-Policy` | camera, microphone, geolocation, accelerometer, gyroscope, payment, usb all denied | Caddy |
| `Cross-Origin-Opener-Policy` / `Cross-Origin-Resource-Policy` | `same-origin` | Caddy |
| `Content-Security-Policy` public site | see below | Astro (`security.csp`) |
| `Content-Security-Policy` panel (`/admin`) | `default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; connect-src 'self'; manifest-src 'self'; base-uri 'none'; form-action 'self'; frame-ancestors 'none'; object-src 'none'` | Caddy (`panel_csp` snippet) |
| `Content-Security-Policy` API JSON/files/errors | `default-src 'none'; frame-ancestors 'none'; base-uri 'none'` | `SecurityHeadersMiddleware` |
| `Content-Security-Policy` API HTML pages (payment simulator, dev admin sign-in) | `default-src 'none'; style-src 'unsafe-inline'; img-src 'self' data:; base-uri 'none'; frame-ancestors 'none'` (no script source at all) | `SecurityHeadersMiddleware` |
| `Content-Security-Policy` Hangfire dashboard | `'self'` plus inline script/style (the dashboard needs them; read-only, board role only) | `SecurityHeadersMiddleware` |

COEP is not set: the site uses no feature that needs cross-origin isolation (ZAP Low alert accepted, see below).

### ZAP baseline on staging (2026-12-10)

First run of `zap-baseline.yml` against https://new.speedcubingmadrid.org (ZAP 2.17.1, passive): **0 High, 1 Medium, 1 Low, 7 Informational**, 61 rules passed.

| Alert | Risk | Decision |
| --- | --- | --- |
| Information Disclosure - Sensitive Information in URL (10024) | Info | **Fixed.** ZAP submitted the contact form as a GET: the React forms had no `method`, so a form sent before its island hydrates would put the fields in the URL (for the login form, the password in the history and the Caddy access log). Every form now has `method="post"`; `web/src/lib/forms.test.ts` fails on any `<form>` without it. Only exception: public filters with no personal field, marked `data-public-filter` (the Liga season and competition filter). |
| CSP: Wildcard Directive (10055), `img-src https:` | Medium | **Fixed.** No content used an external image: `img-src` is now `'self' data:`. Block image `src` must be an internal path (zod `imageSrc`, exported as a JSON Schema `pattern`) and the Markdown sanitiser drops any absolute image URL. An external image needs to be copied to our origin first. |
| Cross-Origin-Embedder-Policy missing (90004) | Low | **Accepted.** The site uses no feature that needs cross-origin isolation (`SharedArrayBuffer`, precise timers); COOP and CORP are already `same-origin`. |
| Cache-control directives (10015), storable content, retrieved from cache (10050) | Info | **Accepted.** Public pages, same for every visitor, served by the micro-cache (`x-cache: HIT`); personal pages send `no-store` (`/hazte-socio` reported as non-storable). |
| Non-storable / storable but non-cacheable (10049), Modern Web Application (10109) | Info | No action. |

### CSP decision: hashes, not nonces

The spec asked for "CSP estricta con nonces". Implemented with **hashes** instead (deviation, to record in `context.md`):

- The public site is cached by the in-process micro-cache (`web/src/lib/cache.ts`, 10 min). A cached HTML page cannot carry a per-request nonce: every visitor would get the same nonce and it would protect nothing, and bypassing the cache for nonce pages would defeat its purpose.
- Astro 7 has a native hash-based CSP (`security.csp` in `web/astro.config.mjs`): at build time it hashes every bundled and inline script and style (including the `astro-island` hydration scripts and the scoped styles) and sends them in a `Content-Security-Policy` response header. Hashes are static per build, so cached pages stay valid; the micro-cache keeps the header (test: second request is `x-cache: HIT` with the header).
- Result: `script-src 'self' 'sha256-...'` and `style-src 'self' 'sha256-...'`, no `unsafe-inline`, no `unsafe-eval`, plus `default-src 'self'; img-src 'self' data:; font-src 'self'; connect-src 'self'; object-src 'none'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'; frame-src 'none'; manifest-src 'self'`.
- Exceptions: the one `is:inline` script (`<html class="js">`, see [web-frontend](web-frontend.md)) is hashed in `astro.config.mjs`. The client zod schemas run with `z.config({ jitless: true })` (`src/lib/client/schemas.ts`): otherwise zod probes `new Function`, the CSP blocks it and the browser reports a CSP violation on every page with a form.
- Rules for page authors: no inline event handlers (`onclick=`), no `style="..."` attributes in markup, no external scripts or styles without adding their hash/origin to the config. Markdown content is sanitised, so authors cannot add them. `web/src/lib/csp-check.ts` (unit tested) and `web/scripts/verify-csp.ts` check a running server: every inline block must have its hash in the header; CI runs it after the web build.
- Browser check: headless Edge against the built server hydrates the islands (`nav--js` class present) with no CSP violation in the console.

The panel is a static Vite build with no inline script, so `script-src 'self'` is strict. It keeps `style-src 'unsafe-inline'` because Mantine injects `<style>` tags at runtime and a static build has no nonce; scripts stay locked, which is what matters against XSS.

### HSTS preload

Only `max-age=31536000` is sent. `includeSubDomains` and `preload` are deliberately off: preloading is hard to undo and affects every subdomain. User-side step: when the domain is final and every subdomain is HTTPS-only, add `includeSubDomains; preload` in `deploy/Caddyfile` and submit it at hstspreload.org.

### What cannot be verified locally

securityheaders.com and Mozilla Observatory need the public HTTPS site. The expected grade is A (all of its checked headers are present; `unsafe-inline` is absent from `script-src` and `style-src` on the public site). Run both against staging and record the result here.

## API hardening

- **CORS closed**: no CORS services are registered, so no `Access-Control-*` header is ever sent; the site and the API share one origin behind Caddy. Test: `SecurityHeadersTests.Cross_origin_requests_never_get_cors_headers` (foreign origin, own origin, `null`, preflight).
- **Errors**: `GlobalExceptionHandler` answers every unhandled exception with a generic `ProblemDetails` (`An unexpected error occurred.` plus a correlation id); the exception goes only to the log. No developer exception page, in any environment. Test: `Unhandled_exceptions_become_a_generic_problem_without_internals` (Development and Production, no message, type or stack trace).
- **Request bodies**: Kestrel limit 1 MiB (`RequestLimits`); Caddy `request_body` 1 MB everywhere and 21 MB only for `POST /api/admin/member-documents`, where the endpoint sets its own 20 MiB + overhead limit and sniffs the content (D-050).
- **CSRF**: a global middleware requires the antiforgery token on cookie-authenticated writes ([identity](identity.md)).
- **Admin authorization**: test `Every_admin_endpoint_requires_authorization` walks the endpoint table and fails if any `/api/admin/**` route lacks an authorization policy.
- **Validation / HTML**: inputs are validated per endpoint (see module docs); user Markdown is sanitised with `sanitize-html` (`web/src/lib/markdown.ts`, tests in `markdown.test.ts`); server-rendered HTML in the API is limited to two development-only pages that HTML-encode every value.
- **Hangfire dashboard**: board role only, read-only, `noindex`, own CSP.
- **`/.well-known/security.txt`**: served by Caddy (RFC 9116): contacts `contacto@speedcubingmadrid.org` and GitHub private reporting, `Expires` one year ahead, Spanish and English. A CI check fails 30 days before it lapses; renew it in `deploy/Caddyfile` every year.

## Board security alerts

The `security-alerts` Hangfire job (every 10 minutes, `Ams.Audit`) reads `audit.audit_log` and mails **one digest** to `Security:AlertEmail` (falls back to `Membership:BoardEmail`, then `Alerts:BoardEmail`; empty = only logged). Other alerts are older and independent: 5xx bursts (`ErrorBurstDetector` via `ServerErrorAlertMiddleware`) and memory ([auditing-and-logging](auditing-and-logging.md)).

| Alert | Audit action | Written today? |
| --- | --- | --- |
| Failed-login spike (`Security:FailedLoginThreshold`, default 10 since the last digest) | `auth.login_failed` | Yes (`LoginAuditTests`) |
| Account lockout | `auth.locked_out` | Yes (`LoginAuditTests`) |
| Admin signed in to the panel | `admin.login` (`data.firstLogin`, `data.method`, `data.reauth`) | Yes (`LoginAuditTests`, `GoogleAdminLoginTests`) |
| Refused Google sign-in to the panel / session ended by the hourly group check | `admin.login_rejected`, `admin.access_revoked` (`data.reason`) | Written (`GoogleAdminLoginTests`); not in the digest yet |
| Role change | `identity.person.roles_changed` | Yes |
| Sensitive reveal | `sensitive.view` | Yes |
| Sensitive export (only when `includeSensitive`) | `members.exported` | Yes |
| Rejected webhook | `webhook.rejected` (entity `webhook`, id = provider) | **No: hook needed in Membership billing** (today only a warning log) |
| 5xx burst | n/a (middleware) | Yes |

The constants live in `Ams.SharedKernel.Auditing.SecurityAuditActions`. A module writes the row with `IAuditLog.RecordAsync` (never sensitive values, IPs or free text in `data`). Until a hook exists the job simply never sees that alert.

How it avoids noise and leaks:

- **Cursor**: `audit.alert_state` stores the last processed audit id, so every row is reported once (dedup). First run only looks `InitialLookback` (15 min) back.
- **Quiet period** (`Security:QuietPeriod`, default 30 min): after a digest, new events wait and go out together in the next one.
- **Spike rule**: fewer failed logins than the threshold are consumed silently; they never accumulate into a false spike.
- **Retries**: a failed send leaves the cursor untouched; the next run retries. A Postgres advisory lock makes concurrent runs harmless.
- **Contents**: counts, UTC times, admin e-mails (staff), entity kind and id, role names. Never the reason text, NIF, IP, user agent or tokens (test checks this). Spanish text.
- **Monthly review** (`security-monthly-review`, 1st of the month 08:00 Madrid): per admin, last month's counts of sensitive views, sensitive exports, role changes and total actions; sent once per month (`alert_state` key `monthly:yyyy-MM`).

External uptime monitor (5-minute checks on `/health`) is not code: user-side step below.

## Checklist status

Legend: **done** = implemented and tested; **user** = needs the user; **tracked** = another document owns the evidence. Items of the account and data-protection rounds link to their documents.

| Checklist item | Status | Evidence |
| --- | --- | --- |
| M0.6 containers non-root, read-only, no-new-privileges, limits | done (defaults, INFRA-REVIEW) | `deploy/docker-compose.yml` |
| M0.7 server hardening, M0.8 encrypted backups, M0.9 secrets, Q-004 SSH | open (infra, not code) | [infrastructure](infrastructure.md), [operations](operations.md) |
| Admin Google-only, session limits, re-auth | done 2026-12-10 (Google OIDC + PKCE, domain and group checks, hourly re-check, `max_age=0` re-auth; dev login refused in Production) | [admin-auth](admin-auth.md); `GoogleAdminLoginTests` |
| Passwords, rate limits, lockout, ALTCHA, tokens, sessions, TOTP | tracked | [identity](identity.md) |
| Field encryption, consents, projection, audit, exports, "Mis datos", retention, no sensitive data in logs | tracked | [data-protection](data-protection.md) |
| Caddy headers, strict CSP | done (hash-based CSP; HSTS preload user-side) | `deploy/Caddyfile`, `web/astro.config.mjs`, `SecurityHeadersMiddleware`; `csp-check.test.ts`, `SecurityHeadersTests` |
| CSRF | done | `AuthSetup.RequireCsrfForCookieAuthenticatedWrites`, [identity](identity.md) |
| CORS closed | done | `SecurityHeadersTests` |
| Validation, sanitised HTML | done (spot-checked) | endpoint validators, `markdown.ts` + tests |
| Uploads sniffed/limited/renamed | done | [member-documents](member-documents.md), D-050; body limits above |
| ProblemDetails without internals | done | `SecurityHeadersTests` |
| Stripe hosted checkout (SAQ A) | done | [stripe](stripe.md): the site only redirects to Stripe |
| Protected `main`, signed commits (Q-008) | user | steps below |
| CodeQL | done; first full run 2026-12-04 (public repo): 5 alerts fixed, 1 dismissed as false positive (see below) | `.github/workflows/codeql.yml` |
| Dependabot | done | `.github/dependabot.yml` |
| `dotnet list package --vulnerable`, `npm audit` | done | `security.yml` jobs `nuget-vulnerabilities`, `npm-audit` |
| Secret scanning + push protection | user | steps below; Trivy also scans for secrets |
| Trivy (images + config) | done | `security.yml` jobs `trivy-fs`, `trivy-images` |
| Pinned action SHAs | done | all actions pinned 2026-11-30 (trivy-action v0.36.0, after the March 2026 tag compromise); `FAIL_ON_UNPINNED=1` makes `workflow-hygiene` enforce it ([github-settings](github-settings.md)) |
| ZAP baseline after staging deploy | done (manual) | First run 2026-12-10: 0 High, findings triaged in [ZAP baseline on staging](#zap-baseline-on-staging-2026-12-10). Not yet called automatically from `deploy.yml` |
| `security.txt` + `SECURITY.md` | done | `deploy/Caddyfile`, `SECURITY.md` |
| Board alerts (spikes, lockouts, admin login, exports, role changes, 5xx, webhooks) | done in the job; 3 hooks pending in Identity/Membership | `SecurityAlertTests`; table above |
| External uptime monitor | user | steps below |
| Monthly sensitive-access review | done | `SecurityAlertTests.Monthly_review_...` |
| Legal texts, records of processing, DPIA, processor agreements | user | m5-security checklist (GDPR section) |
| Incident plan | done | [incident-response](incident-response.md) |

### CodeQL triage (2026-12-04)

| Alert | Where | Outcome |
| --- | --- | --- |
| Client-side XSS + unvalidated URL redirect (2) | `LoginForm.tsx`, post-login `window.location.assign` | Already safe (`isSafeReturnUrl` allows only same-site relative paths), but CodeQL does not recognise the custom check. Fixed in depth: `sameOriginHref` prefixes the fixed site origin to the re-checked path, so no caller can redirect off-site or to `javascript:` |
| Missing regular expression anchor (2) | `menu.test.ts`, `content-pages.test.ts` | Tests asserting the old domain appears nowhere; now `not.toContain('speedcubingmadrid.org')` (same meaning, no regex) |
| Replacement of a substring with itself | `e2e/tests/01-public-site.spec.ts` | No-op `replace('#', '#')` removed |
| Missing origin check in `postMessage` handler | `altcha.worker.ts` | **False positive, dismissed** in GitHub: a dedicated Web Worker only receives messages from the page that created it (`MessageEvent.origin` is empty there), and it only solves a proof-of-work puzzle |

Dismiss a false positive only with a written reason in the alert (Security → Code scanning → alert → Dismiss → False positive), and add it to this table.

## User-side steps

1. **GitHub repository settings**: follow [github-settings](github-settings.md) (public repository, rulesets for `main` and `develop` with pull request + green checks and no review requirement while there is one maintainer (Q-008, D-062), secret scanning + push protection, Dependabot, code scanning via the workflow, private vulnerability reporting, environments `staging` and `infra`).
2. Done 2026-11-30: all actions pinned. Set the repository variable `FAIL_ON_UNPINNED=1` (step in [github-settings](github-settings.md)).
3. Set repository variable `ZAP_ALLOWED_HOSTS` to the staging host before the first ZAP run, and call `zap-baseline.yml` from the staging deploy workflow when it exists.
4. HSTS preload: decide and submit (see above). Renew `security.txt` `Expires` every year.
5. Create an external uptime monitor (5-minute interval on `https://<domain>/health` and the home page) that notifies the board alias.
6. Workspace: enforce 2-step verification for the board and editor groups (U-05); decide the recipient of `Security:AlertEmail` (a board alias, ideally not a mailbox that is also an admin account).
7. Run securityheaders.com and Observatory against staging once it is public; run a ZAP baseline; arrange the external review or pentest before the cutover.
8. Complete the WordPress follow-ups in [incident-response](incident-response.md).
