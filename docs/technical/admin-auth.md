# Admin authentication and `/api/admin` foundation

Admin sign-in is separate from member sign-in. Staging and production use **Google** (Workspace accounts of `speedcubingmadrid.org`, roles from two Google Groups, see [Google sign-in](#google-sign-in)); local development also has a dev login form. Both end in `IAdminSignIn.SignInAsync(http, email, name, roles, options)` (Identity, `Admin/AdminSignIn.cs`), which issues the `admin` cookie.

## Cookie and claims

- Scheme `admin` (`Ams.SharedKernel.Security.AdminAuth`), cookie `__Host-ams-admin`: HttpOnly, Secure, `SameSite=Strict`, session cookie, 30 min sliding idle, 8 h absolute (stored in the ticket as `abs_exp`, checked on every request).
- Claims: `admin_email`, `admin_name` (identity name), roles (`board`, `content_editor`) and `account_id` when the e-mail equals a member login e-mail.
- Ticket items (not claims, so the CSRF token survives changes): `abs_exp`, `auth_time`, `method` (`dev` or `google`) and, for Google, `groups_at` (last successful group check).
- Default scheme stays the member cookie; admin endpoints use policies bound to the `admin` scheme, so a member cookie gives 401 and a content editor on a board endpoint gives 403.

## Policies

| Policy | Requires |
| --- | --- |
| `board` | admin cookie + role `board` (all `/api/admin/**` unless stated) |
| `content_editor` | admin cookie + role `content_editor` or `board` |
| `recent_auth` | `board` plus an authentication no older than `AdminAuth:RecentAuthMinutes` (default 15); applied to the reveal endpoints (Identity, Membership) and to member export (all of it, not only sensitive columns). See [Recent authentication](#recent-authentication) |

`/api/admin/**` responses carry `Cache-Control: no-store` (middleware, includes 401/403). Hangfire `/admin/hangfire` is allowed to the board role only (`BoardDashboardAuthorizationFilter`, read-only).

## Endpoints

- `GET /api/auth/admin-methods` (anonymous): `{ google, devLogin }`, what the panel's login screen offers.
- `GET /api/auth/admin-google?returnUrl=/admin/...[&reauth=1]` (anonymous, rate-limited like the other auth endpoints): redirects to Google; 404 when Google is not configured. Callback `GET /api/admin/auth/google/callback` (handled by the OIDC middleware, not an endpoint). The two anonymous endpoints live under `/api/auth` on purpose: every `/api/admin/**` endpoint requires an admin policy (`SecurityHeadersTests`, `AdminDataAccessTests`).
- `GET /api/dev/admin-login` (Spanish form, antiforgery) and `POST` (303 to `/admin/`): 404 unless `AdminAuth:DevLogin=true`; refused at startup in Production.
- `GET /api/admin/me` (any admin role): `{ email, name, roles, accountId|null, idleExpiresAt }`. `POST /api/admin/logout` (204). `POST /api/admin/reauth` (any admin role, CSRF): see below.
- `GET /api/admin/csrf` and `GET /api/auth/csrf`: antiforgery tokens are bound to the signed-in principal, so the generic endpoint issues an admin token when only the admin cookie authenticates (or with `?scope=admin`). Mutations send `X-CSRF-TOKEN`; the CSRF middleware accepts both cookie schemes. A browser signed in as member and admin at once must use `/api/admin/csrf` for admin mutations.
- People endpoints: see [identity.md](identity.md#admin-people-m4).

## Recent authentication

The ticket stores `auth_time` (round-trip UTC instant) in `AuthenticationProperties.Items`, next to `abs_exp`. It is a property and **not a claim** on purpose: antiforgery tokens are bound to the claims, so changing a claim would invalidate the CSRF token the panel holds. It is set by `IAdminSignIn.SignInAsync` and refreshed by `IAdminSignIn.RefreshAuthTimeAsync` (same claims, same `abs_exp`: re-authenticating never extends the 8 h cap). Tickets without `auth_time` count as stale.

`RecentAuthRequirement` (handler `RecentAuthHandler`, uses `TimeProvider`) succeeds when `now - auth_time <= AdminAuth:RecentAuthMinutes`. `ReauthResultHandler` (an `IAuthorizationMiddlewareResultHandler`) turns a failure caused **only** by that requirement into **403 `application/problem+json` with `code=reauth_required`**; any other failure (wrong role, no cookie) keeps the default 401/403 without that code.

`POST /api/admin/reauth` answers `{ status: "ok" }` after refreshing `auth_time` (dev login) and re-issuing the cookie. For a **Google session** it answers `{ redirectUrl: "/api/auth/admin-google?reauth=1&returnUrl=<panel page from Referer>" }`; the panel navigates there, Google asks for the password again (`max_age=0`, `login_hint` = the admin), and the callback signs in again **keeping `abs_exp`** (the 8 h cap never grows). The callback cannot just refresh the existing ticket: the admin cookie is `SameSite=Strict` and is not sent on the redirect back from Google, so the e-mail and `abs_exp` travel in the protected OIDC state instead. It refuses (`login_error=reauth_mismatch`) a different Google account or an ID token whose `auth_time` is older than 5 minutes (when Google sends `auth_time`). After coming back the admin repeats the action (the page reloaded).

```mermaid
sequenceDiagram
  participant P as Panel
  participant A as API
  P->>A: POST /api/admin/members/{id}/reveal
  A-->>P: 403 {code: reauth_required}
  P->>P: modal "Por seguridad, confirma que sigues siendo tú"
  P->>A: POST /api/admin/reauth (cookie + CSRF)
  A-->>P: 200 {status: ok} + new cookie (auth_time = now)
  P->>A: POST /api/admin/members/{id}/reveal (retry, automatic)
  A-->>P: 200
```

## Google sign-in

OIDC authorization code flow with PKCE (`Microsoft.AspNetCore.Authentication.OpenIdConnect`, scheme `admin-google`, `Admin/GoogleAdminLogin.cs`) against `https://accounts.google.com` (discovery and signing keys fetched by the handler). Scopes `openid email profile`, `response_mode=query` (the callback is a plain GET, so the `SameSite=Lax` correlation and nonce cookies arrive), `hd=speedcubingmadrid.org` and `prompt=select_account` on the authorize URL. The handler never signs Google's principal in: `OnTokenValidated` checks it and issues the `admin` cookie itself.

```mermaid
sequenceDiagram
  participant B as Browser (panel)
  participant A as API
  participant G as Google
  B->>A: GET /api/auth/admin-google?returnUrl=/admin/personas
  A-->>B: 302 accounts.google.com (state, nonce, PKCE, hd)
  B->>G: sign in (Workspace account)
  G-->>B: 302 /api/admin/auth/google/callback?code&state
  B->>A: callback
  A->>G: code + verifier → ID token
  A->>G: Directory hasMember (board group, editors group) as no-reply@
  A-->>B: 302 /admin/personas + __Host-ams-admin (or /admin/?login_error=...)
```

Checks in the callback (`GoogleAdminAccess`), in order:

1. `email_verified` is true, the ID token has `hd` = `Google:HostedDomain` and the e-mail ends in `@` + that domain. Otherwise `login_error=email_unverified` or `wrong_domain`.
2. Roles from the groups: member of `Google:BoardGroup` (default `juntadirectiva@`) → `board`; of `Google:ContentEditorGroup` (default `editores-web@`) → `content_editor`. Membership is direct or nested (Directory `groups.hasMember`). No role → `login_error=not_allowed`. Google unreachable or an error answer → `login_error=unavailable` (fail closed).
3. Rejections are logged and audited as `admin.login_rejected` with `data.reason` only (no e-mail). Sign-ins are `admin.login` with `data.method = "google"` and `data.reauth`.

The return URL is kept only if it is a panel path (`/admin` or `/admin/...`, no `//`, no backslash, no control characters); anything else becomes `/admin/`. The panel shows the Spanish message for each `login_error` code (`panel/src/lib/login.ts`).

**Hourly group re-check.** For Google sessions the admin cookie validation re-reads the groups once `groups_at` is an hour old (on the next request). Same roles: `groups_at` moves and the cookie is renewed. Different roles (removed from a group, or moved between groups): the session ends (401, the panel shows the login screen) and `admin.access_revoked` is audited (`removed_from_groups` or `roles_changed`). If Google cannot answer, the session is kept until the last successful check is 2 hours old, then ends (`google_unavailable`).

**2-step verification** is enforced by Google Workspace for the board and editors groups (from 2027-01-01, so everyone has time to enrol), not checked by the API: reading it needs the Directory users scope, which the service account does not have.

**Google calls without a client library** (`src/Integrations/Ams.Google`): `ServiceAccountTokenSource` signs an RS256 JWT assertion with the service account key (`sub` = `Google:AdminSubject`, the impersonated user) and exchanges it at the key's `token_uri` (RFC 7523); tokens are cached per subject and scope until 5 minutes before they expire. `GoogleDirectory` calls `GET https://admin.googleapis.com/admin/directory/v1/groups/{group}/hasMember/{email}`: 200 `isMember`, 400/404 = not a member (logged: a mistyped group would reject everyone), anything else = `GoogleApiException`. `FakeGoogleDirectory` (`Ams.Google.Testing`) replaces it in tests.

### Google Workspace and Cloud setup (done 2026-12-10)

- Cloud project with the Admin SDK API and the Gmail API; OAuth consent screen **Internal**; OAuth client "Web application" with redirect URIs `https://new.speedcubingmadrid.org/api/admin/auth/google/callback`, `https://speedcubingmadrid.org/api/admin/auth/google/callback` and `https://localhost/api/admin/auth/google/callback`.
- Service account without IAM roles and a JSON key; domain-wide delegation (Admin console → Security → API controls) with the scopes `https://www.googleapis.com/auth/admin.directory.group.member.readonly` and `https://www.googleapis.com/auth/gmail.send`, plus `https://www.googleapis.com/auth/gmail.readonly` for the bounce reader ([messaging](messaging.md#gmail-transport-and-bounces)).
- Impersonated user `no-reply@speedcubingmadrid.org` with a custom admin role that can only read groups.
- Phase 1 adds the group-member write and Drive scopes, the Drive API, the "Groups → Update" privilege and a shared drive: [google-groups-and-drive](google-groups-and-drive.md#google-setup-admin-console-done-by-a-workspace-admin).

### Enabling it on a server

1. Upload the JSON key to the server (Lightsail browser SSH has an upload button; it lands in `/home/ubuntu`) and run `sudo /opt/ams/deploy/scripts/install-google-key.sh /home/ubuntu/<key>.json`. The script copies it into the key volume as `/keys/google-service-account.json` (owner `app`, mode 600) and deletes the uploaded copy. The nightly backup includes it (`files-*.tar.age`, `keys/`).
2. Add to `/opt/ams/.env`: `Google__ClientId=<client id>`, `Google__ClientSecret=<secret>`, `Google__ServiceAccountKeyPath=/keys/google-service-account.json`; then recreate the containers (`docker compose ... up -d`, see [operations](operations.md#server-files-and-deploys)).
3. Open `/admin/`: "Entrar con Google" appears when the three settings are present (`GET /api/auth/admin-methods`).

## System and history endpoints

- `GET /api/admin/system` (`board`, host `Ams.Api/Hosting/AdminSystemEndpoints.cs` because the host owns Hangfire): `{ hangfireEnabled, jobs:[{id, cron, timeZone, lastExecution, lastState, nextExecution, error}], backupLastSuccess, backupConfigured, audit:[...100 newest] }`. Jobs come from `JobStorage` recurring jobs (empty when Hangfire is disabled). `backupLastSuccess` reads the file in `Backup:HeartbeatFile` (written by `deploy/scripts/backup-db.sh`); it is `null` when the file is missing (compose mounts the host `STATUS_DIR` read-only at `/data/status`, see [operations](operations.md#backup)). Audit rows come from `IAuditApi.GetLatestAsync` and carry `id, occurredAt, action, entity, entityId, actorEmail` and `data: null` (no IP, no user agent, no values).
- `GET /api/admin/people/{id}/history?page=&pageSize=` (`board`, Audit module): `PagedResult` of every audit row whose entity id is the account (audit rows and `sensitive.view` rows, newest first) with `data` (field names, reasons; never values). `IAuditApi` now has `GetLatestAsync` and `GetForEntityAsync`.

## Audit

`ICurrentUser.ActorEmail` (default interface member) is filled from `admin_email` and stored in `audit.audit_log.actor_email` (migration `AddActorEmail`); `ActorId` is the linked `account_id`. Errors are ProblemDetails with `code`; list types are `PagedQuery`/`PagedResult<T>` (SharedKernel; page 1-based, default 50, max 100).

## Tests

`tests/Ams.Api.IntegrationTests/Admin/`: `AdminTestAuth.SignInAsync(client, role, email?)` signs a test `ApiClient` in through the dev form and fetches the CSRF token. `GoogleAdminLoginTests` run the real OIDC handler against a simulated Google (static discovery document, a token endpoint that returns ID tokens signed with a test RSA key, `FakeGoogleDirectory`, `FakeTimeProvider`): PKCE and `hd` on the authorize URL, board and editor roles, wrong domain / not in the groups / Google down refused, return URL kept inside the panel, re-authentication with `max_age=0` (another account or an old sign-in refused), hourly re-check and the outage grace period. `tests/Ams.Google.Tests` checks the signed assertion, the token cache and the Directory answers. `AdminRecentAuthTests` use a `FakeTimeProvider` (fresh login ok, +16 min gives `reauth_required`, reauth, configured window, absolute cap kept). Tests that build their own admin cookie must set `auth_time` (see `AdminMembersHost`).

## Web roles vs admin session

Two separate things:

- **Admin session** (this document): cookie `admin`, policies `board`, `content_editor`, `recent_auth`. It is the only thing that authorises `/api/admin/**` and the panel.
- **Web roles** (`identity.account_roles`, see [identity.md](identity.md#web-roles-identityaccount_roles)): attached to the member account and exposed in `GET /api/me` as `roles` and `showAdminPanel`. The public site uses them only to show an "Admin" button (board role only) that links to `/admin`; the panel still asks for the admin sign-in. Having the role grants no API access.

**Automatic sync.** `AdminSignIn.SignInAsync` looks for a member credential whose login e-mail equals the admin e-mail. If found, it copies the admin's roles to that account with `source=admin_login` and `granted_by_email` = the admin e-mail (audited as `identity.person.roles_changed` with `added`, `removed`, `source`). With **Google** the groups are the source of truth: roles with `source=admin_login` that the groups no longer give are removed at that sign-in. The dev login only adds. Roles set by hand (`source=manual`, `PUT /api/admin/people/{id}/roles`) are never touched automatically. A board member cannot remove their own `board` role (409 `cannot_remove_own_board_role`). No matching member means no grant (the admin still gets the admin session).
