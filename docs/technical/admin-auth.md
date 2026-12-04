# Admin authentication and `/api/admin` foundation

Admin sign-in is separate from member sign-in. Google OIDC (M2.9, needs U-05) is not built yet; today only the dev login exists. The seam is `IAdminSignIn` (Identity, `Admin/AdminSignIn.cs`): the future OIDC callback calls `SignInAsync(http, email, name, roles)`.

## Cookie and claims

- Scheme `admin` (`Ams.SharedKernel.Security.AdminAuth`), cookie `__Host-ams-admin`: HttpOnly, Secure, `SameSite=Strict`, session cookie, 30 min sliding idle, 8 h absolute (stored in the ticket as `abs_exp`, checked on every request).
- Claims: `admin_email`, `admin_name` (identity name), roles (`board`, `content_editor`) and `account_id` when the e-mail equals a member login e-mail.
- Default scheme stays the member cookie; admin endpoints use policies bound to the `admin` scheme, so a member cookie gives 401 and a content editor on a board endpoint gives 403.

## Policies

| Policy | Requires |
| --- | --- |
| `board` | admin cookie + role `board` (all `/api/admin/**` unless stated) |
| `content_editor` | admin cookie + role `content_editor` or `board` |
| `recent_auth` | `board` plus an authentication no older than `AdminAuth:RecentAuthMinutes` (default 15); applied to the reveal endpoints (Identity, Membership) and to member export (all of it, not only sensitive columns). See [Recent authentication](#recent-authentication) |

`/api/admin/**` responses carry `Cache-Control: no-store` (middleware, includes 401/403). Hangfire `/admin/hangfire` is allowed to the board role only (`BoardDashboardAuthorizationFilter`, read-only).

## Endpoints

- `GET /api/dev/admin-login` (Spanish form, antiforgery) and `POST` (303 to `/admin/`): 404 unless `AdminAuth:DevLogin=true`; refused at startup in Production.
- `GET /api/admin/me` (any admin role): `{ email, name, roles, accountId|null, idleExpiresAt }`. `POST /api/admin/logout` (204). `POST /api/admin/reauth` (any admin role, CSRF): see below.
- `GET /api/admin/csrf` and `GET /api/auth/csrf`: antiforgery tokens are bound to the signed-in principal, so the generic endpoint issues an admin token when only the admin cookie authenticates (or with `?scope=admin`). Mutations send `X-CSRF-TOKEN`; the CSRF middleware accepts both cookie schemes. A browser signed in as member and admin at once must use `/api/admin/csrf` for admin mutations.
- People endpoints: see [identity.md](identity.md#admin-people-m4).

## Recent authentication

The ticket stores `auth_time` (round-trip UTC instant) in `AuthenticationProperties.Items`, next to `abs_exp`. It is a property and **not a claim** on purpose: antiforgery tokens are bound to the claims, so changing a claim would invalidate the CSRF token the panel holds. It is set by `IAdminSignIn.SignInAsync` and refreshed by `IAdminSignIn.RefreshAuthTimeAsync` (same claims, same `abs_exp`: re-authenticating never extends the 8 h cap). Tickets without `auth_time` count as stale.

`RecentAuthRequirement` (handler `RecentAuthHandler`, uses `TimeProvider`) succeeds when `now - auth_time <= AdminAuth:RecentAuthMinutes`. `ReauthResultHandler` (an `IAuthorizationMiddlewareResultHandler`) turns a failure caused **only** by that requirement into **403 `application/problem+json` with `code=reauth_required`**; any other failure (wrong role, no cookie) keeps the default 401/403 without that code.

`POST /api/admin/reauth` answers `{ status: "ok" }` after refreshing `auth_time` (dev login) and re-issuing the cookie. **M2.9 seam**: with Google the same endpoint will not refresh anything itself; it returns `{ redirectUrl }` pointing to the OIDC authorize URL with `max_age=0` (and `prompt=login`) and a return URL back to the panel; the OIDC callback validates the fresh `auth_time` and calls `RefreshAuthTimeAsync`. The panel already handles both shapes.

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

## System and history endpoints

- `GET /api/admin/system` (`board`, host `Ams.Api/Hosting/AdminSystemEndpoints.cs` because the host owns Hangfire): `{ hangfireEnabled, jobs:[{id, cron, timeZone, lastExecution, lastState, nextExecution, error}], backupLastSuccess, backupConfigured, audit:[...100 newest] }`. Jobs come from `JobStorage` recurring jobs (empty when Hangfire is disabled). `backupLastSuccess` reads the file in `Backup:HeartbeatFile` (written by `deploy/scripts/backup-db.sh`); it is `null` when the file is missing (compose mounts the host `STATUS_DIR` read-only at `/data/status`, see [operations](operations.md#database-backup)). Audit rows come from `IAuditApi.GetLatestAsync` and carry `id, occurredAt, action, entity, entityId, actorEmail` and `data: null` (no IP, no user agent, no values).
- `GET /api/admin/people/{id}/history?page=&pageSize=` (`board`, Audit module): `PagedResult` of every audit row whose entity id is the account (audit rows and `sensitive.view` rows, newest first) with `data` (field names, reasons; never values). `IAuditApi` now has `GetLatestAsync` and `GetForEntityAsync`.

## Audit

`ICurrentUser.ActorEmail` (default interface member) is filled from `admin_email` and stored in `audit.audit_log.actor_email` (migration `AddActorEmail`); `ActorId` is the linked `account_id`. Errors are ProblemDetails with `code`; list types are `PagedQuery`/`PagedResult<T>` (SharedKernel; page 1-based, default 50, max 100).

## Tests

`tests/Ams.Api.IntegrationTests/Admin/`: `AdminTestAuth.SignInAsync(client, role, email?)` signs a test `ApiClient` in through the dev form and fetches the CSRF token. `AdminRecentAuthTests` use a `FakeTimeProvider` (fresh login ok, +16 min gives `reauth_required`, reauth, configured window, absolute cap kept). Tests that build their own admin cookie must set `auth_time` (see `AdminMembersHost`).

## Web roles vs admin session

Two separate things:

- **Admin session** (this document): cookie `admin`, policies `board`, `content_editor`, `recent_auth`. It is the only thing that authorises `/api/admin/**` and the panel.
- **Web roles** (`identity.account_roles`, see [identity.md](identity.md#web-roles-identityaccount_roles)): attached to the member account and exposed in `GET /api/me` as `roles` and `showAdminPanel`. The public site uses them only to show an "Admin" button (board role only) that links to `/admin`; the panel still asks for the admin sign-in. Having the role grants no API access.

**Automatic sync.** `AdminSignIn.SignInAsync` (the seam shared by the dev login and, later, the Google callback) looks for a member credential whose login e-mail equals the admin e-mail. If found, it adds the admin's roles to that account with `source=admin_login` and `granted_by_email` = the admin e-mail (audited as `identity.person.roles_changed` with `source`). It never removes roles: removal is manual from the person file in the panel (`PUT /api/admin/people/{id}/roles`). A board member cannot remove their own `board` role (409 `cannot_remove_own_board_role`). No matching member means no grant (the admin still gets the admin session). TODO(M2.9): with Google the Workspace group check becomes the source of truth for roles with `source=admin_login`.
