# WCA account (sign in, sign up, link)

Phase 1 of the WCA account (D-072). Functional description: [accounts](../functional/accounts.md#wca-account). The OAuth client lives in `Ams.Wca` ([wca-integration](wca-integration.md#oauth-sign-in-with-the-wca)); everything else is in the Identity module (`src/Modules/Ams.Identity/Auth/Wca*.cs`).

## Setup (once)

One WCA OAuth application serves staging, production and local tests: the API builds the redirect URI from `App:PublicBaseUrl`, so changing the domain at cutover needs no WCA change if every address is registered up front.

1. On the WCA site, signed in with the account that owns the application: **https://www.worldcubeassociation.org/oauth/applications** → the AMS application → **Edit**.
2. **Redirect URI**, one per line (all https):
   ```
   https://new.speedcubingmadrid.org/api/auth/wca/callback
   https://speedcubingmadrid.org/api/auth/wca/callback
   https://www.speedcubingmadrid.org/api/auth/wca/callback
   https://localhost/api/auth/wca/callback
   ```
   (`localhost` only to try the real WCA from the local stack instead of the simulator.) **Scopes**: `public` only. Save.
3. On the server, add to `/opt/ams/.env` (mode 600; never in chat, tickets or the repo):
   ```
   Wca__OAuth__ClientId=<Application UID>
   Wca__OAuth__ClientSecret=<Secret>
   ```
   then recreate the api: `docker compose ... up -d api` (not `restart`: env files are read on create). The same two lines stay valid after the cutover; the `.env` is in the encrypted backup.

**Check** (none of these prints the secret):

- Server has the values: `sudo grep -cE '^Wca__OAuth__(ClientId|ClientSecret)=.+' /opt/ams/.env` → `2`.
- API picked them up: `curl -s https://new.speedcubingmadrid.org/api/auth/wca` → `{"enabled":true}` (`false` = not set or api not recreated).
- WCA side: `curl -s -o /dev/null -w '%{redirect_url}\n' https://new.speedcubingmadrid.org/api/auth/wca/start` shows the WCA authorize URL; opening it in a browser must show the WCA consent page, not "The redirect uri included is not valid" (that message = the redirect URI is missing on the WCA application).
- End to end: "Entrar con la WCA" on `/acceder` comes back to the site (a new WCA person lands on `/registro?wca=1`).

Using the same client secret in staging and production is a deliberate trade-off (set up once); if a separate staging server is created later, give it its own WCA application.

## Flow

```mermaid
sequenceDiagram
    participant B as Browser
    participant A as API (Identity)
    participant W as WCA
    B->>A: GET /api/auth/wca/start?returnUrl= (or POST /api/me/wca/link {password})
    A-->>B: __Host-ams-wca cookie (state, PKCE verifier, mode, return URL, account + stamp for a link)
    A-->>B: 302 WCA /oauth/authorize (scope public, state, code_challenge S256)
    B->>W: sign in, consent
    W-->>B: 302 /api/auth/wca/callback?code&state
    B->>A: callback (cookie)
    A->>W: POST /oauth/token (code, redirect_uri, client secret, code_verifier)
    A->>W: GET /api/v0/me (Bearer)
    A-->>B: 302 return URL (signed in) / /registro?wca=1 (sign-up) / /cuenta?tab=acceso&wca=confirm (link: confirm first) / ?wca_error=<code>
```

- **State**: random 256-bit value in the Data-Protection-encrypted cookie `__Host-ams-wca` (HttpOnly, Secure, SameSite=Lax, 10 minutes). The callback reads and **deletes** it first (single use) and compares `state` ordinally; anything missing, expired or different → `/acceder?wca_error=failed`. The access token is used once for `/me` and never stored or logged.
- **Redirect URI**: `App:PublicBaseUrl + /api/auth/wca/callback` (Caddy only proxies `/api/*`). It must be registered in the WCA OAuth application exactly.
- **Errors** (`?wca_error=`): `cancelled` (WCA `access_denied`), `failed`, `unavailable` (token or `/me` failed), `wca_id_has_account` (the WCA ID is on an account not linked to any WCA account, most likely the person's own password account: sign in and link; no board mail), `wca_id_taken`, `wca_account_taken`, `wca_id_mismatch`, `account_inactive`, `session_changed`, `wca_already_linked`. The web maps them in `web/src/lib/client/wca.ts`.

`GET /api/auth/wca` → `{enabled}` tells the web whether to show the WCA buttons; it is outside the `auth-ip` rate limit (every sign-in page reads it).

**Header after the round trip**: the site header caches the visitor's state ("anonymous") in `sessionStorage` for 3 minutes, and the WCA round trip is made of full-page redirects that run no island code. Every way out to the WCA (the "Entrar con la WCA" link, a WCA ID typed on `/acceder`, the link form in Mi cuenta) therefore calls `forgetHeaderBeforeWca()` first, so the header asks `/api/auth/session` again on the way back and shows "Mi cuenta" at once. E2E `09-wca` checks it.

## Modes

| Mode | Started by | Result |
| --- | --- | --- |
| Login | `GET /api/auth/wca/start?returnUrl=` (anonymous, 404 when disabled) | External login `(wca, <WCA user id>)` found → normal cookie session (`SignInService`, no 2FA step: WCA accounts have no TOTP); deactivated account → `account_inactive`. A WCA ID that appeared since the last sign-in is saved (unless taken). Not found → pending sign-up |
| Sign-up | Login mode without a linked account | WCA person in the protected cookie `__Host-ams-wca-signup` (30 min) → `/registro?wca=1`. A WCA ID already on another account is refused before: `wca_id_has_account` when that account has no WCA link (no board mail), else `wca_id_taken` + board mail |
| Link | `POST /api/me/wca/link {password, returnUrl}` (signed in, CSRF, `auth-account` rate limit, password checked; failures count towards lockout) → `{redirectUrl}` | Cookie carries the account id and the **security stamp**; the callback requires the same signed-in account and an unchanged stamp (`session_changed` otherwise) |

### Sign-up

`GET /api/auth/wca/signup` returns the prefill (`firstName` = first word of the WCA name, `lastName` = the rest, `wcaId`) or 404 `wca_signup_expired`. The web posts the normal combined registration `POST /api/membership/register` with `wca: true`, no `password` and no `altcha` (the WCA sign-in plus the single-use pending cookie replace the anti-spam check). Membership validates the profile part as usual and calls `IIdentityApi.RegisterWithWcaAsync`, which:

- reads and deletes the pending cookie (`WcaSignupExpired` → 400 `wca_signup_expired`);
- WCA account already linked → 409 `wca_already_linked`; WCA ID on another account → 409 `wca_id_taken` + board mail;
- e-mail already registered → mail `wca-email-registered` to the owner, answer 202 like a creation (Q-001);
- otherwise creates the account (`wca_user_id`, `wca_id`, `country`), the external login, a credential with the login e-mail and `password_hash = NULL`, the confirmation mail, audit `identity.wca_signup` and event `WcaLinked` / `WcaAccountLinked`. A unique violation (race) deletes the half-made account.

Then the orchestrator stores birth date, NIF, guardian and consents exactly as for a password registration.

### Link

`POST /api/me/wca/link {password}` checks the password and starts the flow (the return page is always `/cuenta?tab=acceso`). The callback does **not** link: it stores the WCA person in the protected cookie `__Host-ams-wca-link` (10 minutes, bound to the account and the security stamp that started it) and redirects to `/cuenta?tab=acceso&wca=confirm`. The page reads `GET /api/me/wca/link/pending` → `{name, wcaId, wcaUserId}` (404 `wca_link_expired`) and asks "¿Es esta tu cuenta de la WCA?":

- `POST /api/me/wca/link/confirm` (rate limit `auth-account`) deletes the cookie and runs `LinkAsync` → 204, or 409 with the error code below.
- `DELETE /api/me/wca/link/pending` → 204: "No es mi cuenta", nothing linked, no board mail.

Why: the WCA cannot be made to ask for its password again. Its OAuth server (Doorkeeper + doorkeeper-openid_connect) only honours `prompt=login` for `openid` requests, and its `reauthenticate_resource_owner` hook just redirects to the WCA login page without coming back to the authorization; there is no sign-out URL a third party can use. A browser that is already signed in to someone else's WCA account would therefore bring that account back silently.

`WcaAccountService.LinkAsync`, after the checks (WCA account on another account → `wca_account_taken`; this account already linked → `wca_already_linked`; WCA ID on another account → `wca_id_taken`; a board-typed WCA ID different from the WCA one → `wca_id_mismatch`; each conflict audits `identity.wca_conflict` and mails the board): in one transaction it adds the external login (with `had_password` = the account had a password), sets `wca_user_id`/`wca_id`/`wca_name` (and `country` if empty), **clears the password hash, TOTP secret and 2FA flag, deletes the recovery codes and voids pending reset links**, then rotates the security stamp, revokes the other sessions, re-issues the current cookie, audits `identity.wca_linked` and mails `wca-linked` (with a close-sessions link).

### Unlink

`POST /api/me/wca/unlink {newPassword}` (rate limit `auth-account`; password rules as for a change of password) → `WcaAccountService.UnlinkAsync`: only when the external login has `had_password` (otherwise 409 `wca_unlink_not_allowed`; a WCA sign-up has no e-mail/password to fall back to; not linked → 409 `wca_not_linked`). It removes the external login, clears `wca_user_id`, **`wca_id`** (decided: it may belong to the wrong WCA account) and `wca_name`, writes `WcaUnlinked`, sets the new password (new security stamp), revokes the other sessions, re-issues the current cookie, audits `identity.wca_unlinked` and mails `wca-unlinked` (close-sessions and reset links). 2FA is not restored (it was removed at link time; the person can enable it again).

Rows linked before migration `AddWcaNameAndUnlink` got `had_password = false`. Migration `BackfillWcaHadPassword` repairs them: linking clears the password hash, so it compares timestamps instead (a WCA sign-up writes the credential and the external login with the same instant; a link is added to an older credential). They have no `wca_name` until the next WCA sign-in.

**By the board** (panel, person file > Seguridad de la cuenta > "Desvincular la WCA"; `POST /api/admin/people/{id}/security/wca-unlink {reason}`, board only, recent sign-in): works for any WCA account, including a WCA sign-up. Same data changes and `WcaUnlinked` event as above, but no password is set: every session is revoked, the stamp rotated, the audit is `identity.security.wca_unlinked` `{reason, hadWcaId, sessionsRevoked}` and the mail `wca-unlinked-board` sends the person to `/recuperar` to choose a password. Details in [Identity](identity.md#board-side-account-security-actions-m5).

## Accounts without password

`login_email` stays required and unique, `password_hash` is null. Effects:

- `/api/auth/login` answers the generic `invalid_credentials` (no enumeration); the web adds the WCA hint when the WCA sign-in is enabled.
- `/api/auth/forgot-password` mails `wca-login-hint` instead of a reset link (same 202). `/api/auth/reset-password` refuses tokens of WCA accounts (`invalid_token`).
- `PUT /api/me/email` and `PUT /api/me/password` answer 409 `wca_account`; the Acceso tab hides them and the 2FA panel when `GET /api/me/wca` says `linked && !hasPassword`.

## Notice and "Todavía no he competido"

`GET /api/me/wca` → `{enabled, linked, wcaId, hasPassword, showNotice, wcaName, wcaUserId, canUnlink}` (`wcaName` is the WCA account's name, refreshed at each WCA sign-in; `canUnlink` = linked with `had_password`). `showNotice` is true when the WCA sign-in is enabled, the account is **not linked** and has no WCA ID, and `accounts.wca_not_yet_at` is null or the last non-cancelled Madrid competition ended on or after that day (`ICompetitionsApi.LastMadridCompetitionEndAsync`). `PUT /api/me/wca/not-yet` stores now. Linked accounts without WCA ID get no notice: the nightly job handles them.

A guardian can also link the WCA account of a child without own access (`/api/me/ward-wca`, flow mode `LinkWard`): see [guardianships](guardianships.md#wca-for-a-child). A WCA sign-in for such a child answers `wca_no_own_access` until it has own access.

The league adds two e-mails for members without a WCA ID: "Vincula tu cuenta de la WCA" after each Madrid competition and "¿Eres tú?" for name matches of new WCA IDs: see [league](league.md#members-without-a-wca-id).

## Nightly WCA ID check

Hangfire job `wca-id-check` (`IIdentityJobs.CheckWcaIdsAsync`, 01:30 Madrid, default queue): up to 500 accounts with `wca_user_id` and no `wca_id` (oldest first), one `GET /api/v0/users/{id}` each through the rate-limited `IWcaClient` (only `wca_id` is read; the payload's e-mail is ignored). A new ID is saved with event `WcaLinked`, audit `identity.wca_id_assigned` and mail `wca-id-assigned`; an ID already on another account is not saved and the board is mailed (kind `nightly`, repeated every night until fixed). A WCA failure ends the run; the next night retries.

## Mails (templates `identity/*`)

| Template | Subject | To |
| --- | --- | --- |
| `wca-linked` | Has vinculado tu cuenta de la WCA | The account |
| `wca-unlinked` | Has desvinculado tu cuenta de la WCA | The account (after unlinking) |
| `wca-unlinked-board` | Se ha desvinculado tu cuenta de la WCA | The account (after the board unlinked it) |
| `wca-email-registered` | Ya tienes una cuenta en AMS | Owner of an e-mail used in a WCA sign-up |
| `wca-login-hint` | Tu cuenta de AMS entra con la WCA | "Forgot password" of a WCA account |
| `wca-id-assigned` | Ya tienes WCA ID / *X* ya tiene WCA ID | The account (nightly job); for a minor its guardians (`GuardianAudience`, [guardianships](guardianships.md#notices-to-every-guardian)) |
| `wca-conflict-board` | WCA ID ya vinculado | `Membership:BoardEmail` (else `Alerts:BoardEmail`); user names only, never e-mails |

## Events

`Ams.Identity.Contracts.WcaLinked(OccurredAt, AccountId, WcaId)`, `WcaAccountLinked(OccurredAt, AccountId, WcaUserId)` and `WcaUnlinked(OccurredAt, AccountId)`, written to the Identity outbox in the same transaction as the change. No consumer yet (phase 2: competition history, member list).

## Dev simulator

`Wca:OAuth:Simulator=true` (set in `deploy/docker-compose.dev.yml`; refused at start-up when `App:Mode=Production`) registers `FakeWcaOAuthClient` and the page `GET /api/dev/wca/authorize` ("Simulador — no es la WCA"): the developer types a WCA user number, WCA ID (empty = never competed), name and country; `GET /api/dev/wca/approve` issues a one-time code and redirects to our callback. Only our own callback is accepted as redirect. Both routes answer 404 without the simulator.

## Tests

- `tests/Ams.Wca.Tests/WcaOAuthTests.cs`: authorize URL, token exchange + `/me`, refused code (no secret in the message), PKCE, WCA ID normalisation, fake one-time codes, user lookup.
- `tests/Ams.Api.IntegrationTests/WcaAccountTests.cs` (host with the simulator): forged/missing state, cancel, sign-up + sign-in, taken e-mail, taken WCA ID + board mail, link with confirmation (nothing linked before `link/confirm`, password removed, other sessions out, forgot-password hint, second link refused) and unlink (new password checked, WCA ID removed, password login works, the WCA account is free again), "No es mi cuenta" and a WCA sign-up that cannot be unlinked, board unlink of a WCA sign-up (signed out, WCA data gone, mail, real reset link, WCA account free again), link after sign-out, notice and not-yet, config endpoint, expired sign-up, nightly check, simulator redirect guard.
- e2e `e2e/tests/09-wca.spec.ts`: sign-up with the WCA through the UI, link from Mi cuenta, WCA ID in the login field.
