# Identity

> Sign-in, sign-up and link with the WCA: [wca-account](wca-account.md). Parents and guardians acting on child accounts: [guardianships](guardianships.md).

> Covers validation rules and username generation (M2.2), the data model and credential mapping (M2.1), passwords (M2.3), cookie sessions (M2.4), the auth endpoints (M2.5) and ALTCHA (M2.6). Profile data and consents (M2.7) come later. The M5 additions (optional TOTP 2FA, the "close all sessions" link, recent-auth on role changes) are in [Two-step verification](#two-step-verification-m5-totp) and [Close all sessions](#close-all-sessions-link-m5). Related: [data model](data-model.md#identity-schema), [configuration](configuration.md), [accounts (functional)](../functional/accounts.md).

## Validation rules and username generation

All code lives in `src/Modules/Ams.Identity/Domain/` (all `internal`), tests in `tests/Ams.Identity.Tests/`. Everything here is pure: no DB, no HTTP. Time comes from an injected `TimeProvider`; "today" is the calendar date in `Europe/Madrid` (`MadridClock`).

### Username (`UsernameGenerator`)

`firstname.lastname`, built from the first token of the first name and the first token of the last name.

- Tokens are split on whitespace, hyphen, `_` and `.`; the first token that still has content after cleaning is used.
- Diacritics are removed (Unicode FormD), lower-cased, only `[a-z0-9]` kept inside a token (apostrophes dropped). Final username matches `^[a-z0-9._]{3,30}$`.
- Length: cut to 30 (a dangling `.` is removed); shorter than 3 is padded with `0`; no usable tokens at all gives `user`. Only one usable token gives that token alone.
- Collision: suffix `2`, `3`, ... appended (stem is shortened so the result stays <= 30). The check is injected: `Func<string, CancellationToken, Task<bool>> isTaken`. The unique index in the DB (M2.1) remains the source of truth, so the caller retries on a race.

| First name | Last name | Username |
| --- | --- | --- |
| María José | García-López | `maria.garcia` |
| Íñigo | Muñoz | `inigo.munoz` |
| Conor | O'Brien | `conor.obrien` |
| Núria | Çelik | `nuria.celik` |
| Pablo | Pérez (taken) | `pablo.perez2` |
| X | (empty) | `x00` |

Names in non-Latin scripts that reduce to nothing fall back to `user`.

### Field rules (`IdentityRules`, FluentValidation)

Error messages are stable codes (`name_invalid`, `birth_date_future`, ...); the UI maps them to Spanish text.

| Field | Rule |
| --- | --- |
| First / last name | required, 1-60 chars (trimmed), Unicode letters, spaces, hyphen, apostrophe (`'` or `’`); must start with a letter |
| Birth date | `1900-01-01` to today (Madrid date) |
| Email | trimmed and lower-cased (`IdentityRules.NormalizeEmail`), <= 254 chars, `local@domain.tld` shape (one `@`, no spaces, dot in domain, local part <= 64) |
| Password | 12-128 characters, **no composition rules**. The breached-password (HIBP) check is separate (M2.3) |

### NIF / NIE (`NifValidator`)

- DNI: 8 digits + control letter `TRWAGMYFPDXBNJZSQVHLCKE[number mod 23]`.
- NIE: `X`/`Y`/`Z` + 7 digits + letter; the prefix is replaced by `0`/`1`/`2` and the same algorithm applies.
- Input may be lower-case and contain whitespace or hyphens; `TryNormalize` returns the compact upper-case form (`12345678-z` gives `12345678Z`) and the kind (DNI/NIE). Used from M3.

### Age (`AgeCalculator`)

`AgeOn(birth, date)`, `Age`, `IsMinor` (< 18), `IsUnder14`, `TurnsEighteenOn`, `TurnsFourteenOn`, all on the Madrid calendar date.

**29 February choice:** in non-leap years the birthday of someone born on 29 February is **1 March**. They therefore turn 18 on 1 March (never a day early), which is the conservative reading for legal thresholds. In leap years the birthday is 29 February.

## Data model and credential mapping (M2.1)

Tables and ERD: [data model](data-model.md#identity-schema). Code: `src/Modules/Ams.Identity/Infrastructure/` (`Entities.cs`, `IdentityDbContext.cs`, migration `InitialCreate`).

- **Accounts vs credentials.** `accounts` is the person (name, encrypted birth date, WCA link). `credentials` is optional and is the e-mail/password way in; an account without credentials or WCA login cannot sign in by itself (its guardians manage it, phase 1). `external_logins` and `guardianships` exist but stay empty until phase 1.
- **`ApplicationCredential : IdentityUser<Guid>`** is mapped to `identity.credentials`. `UserName` is the login e-mail (column `login_email`, lower-case, enforced by a check constraint), `NormalizedUserName` is `normalized_login_email`. `Email`/`NormalizedEmail` are overridden as aliases of the user name and not mapped, so there is a single unique e-mail column. `PhoneNumber*` are not mapped. `Id` is a GUID v7 generated in the constructor (`IdentityUser<Guid>` leaves it empty).
- **No role/claim/token tables.** `IdentityDbContext` is a plain `DbContext` with only the module tables; `AddIdentityCore<ApplicationCredential>().AddEntityFrameworkStores<IdentityDbContext>()` resolves to `UserOnlyStore`, which touches only the credential table for the features we use. Do not call `UserManager` claim/login/token/authenticator-key APIs: their tables do not exist (2FA uses our own `totp_secret`, `two_factor_enabled`, `totp_last_step` and the `recovery_codes` table, see [Two-step verification](#two-step-verification-m5-totp); Google roles come from groups).
- **Encryption.** `accounts.birth_date` (purpose `Ams.Identity.accounts.birth_date`) and `credentials.totp_secret` (purpose `Ams.Identity.credentials.totp_secret`) use Data Protection converters; SQL cannot filter them (Q-002). Tests read the raw column to prove no plain text is stored.
- **Registration.** `AddIdentityModule` calls `AddModuleDbContext<IdentityDbContext>("identity")` (history table `identity.__ef_migrations_history`, outbox `identity.outbox_messages`), registers `UsernameAllocator` and the Identity Core services. The cookie scheme is described in [Sessions](#sessions-and-cookies-m24); there is no `SignInManager` (sign-in is our own session service).

### Username allocation (`UsernameAllocator`)

`CreateAccountAsync(firstName, lastName, ...)` asks `UsernameGenerator` for the first free name (the `isTaken` delegate is an `EXISTS` query on `username`) and inserts. If two requests pick the same name at once, the unique index `ix_accounts_username` rejects the loser with SQLSTATE `23505`; the allocator detaches the entity and retries (up to 10 times), and the fresh check now sees the winner and takes the next suffix. Other unique violations are not swallowed.

### E-mail tokens (D-008, `identity.email_tokens`)

Our own table instead of Identity's DataProtection tokens, so tokens are hashed and single-use: `purpose` (`confirm_email`, `reset_password`, `change_email`, `close_sessions`), `token_hash` (lower-case hex SHA-256 of the random token mailed to the user; the token itself is never stored), `new_email` (only for `change_email`), `expires_at` (1 h; 24 h for `close_sessions`), `used_at` (set on use; a used or expired row is never accepted). Issued and consumed by `EmailTokenService` (M2.5): a new token voids older unused ones of the same account and purpose; consuming is one atomic `UPDATE ... WHERE used_at IS NULL AND expires_at > now`, so a token works once even under concurrency.

## Passwords (M2.3)

Registered in `IdentityModule.AddIdentityCredentials`:

| Setting | Value |
| --- | --- |
| Hash | ASP.NET Identity V3, PBKDF2-HMAC-SHA512, `PasswordHasherOptions.IterationCount = 210_000` (old hashes keep working and are re-hashed on the next successful login) |
| Length | minimum 12 (`PasswordOptions.RequiredLength`, error `PasswordTooShort`), maximum 128 (`PasswordMaxLengthValidator`, error `PasswordTooLong`) |
| Composition | none (no digit/case/symbol rules) |
| Lockout | 5 failed attempts lock the credential for 15 minutes (`AllowedForNewUsers = true`) |
| E-mail confirmation | `SignIn.RequireConfirmedEmail = false` (users can use the site before confirming) |
| Unique e-mail | enforced by the user-name validator plus the unique indexes (login e-mail is the user name). `RequireUniqueEmail` is `false` because its lookup would target the aliased, unmapped `Email` property; look users up with `FindByNameAsync` |

### Breached-password check (`HibpPasswordValidator`)

An `IPasswordValidator<ApplicationCredential>` using the [Have I Been Pwned range API](https://haveibeenpwned.com/API/v3#PwnedPasswords):

1. SHA-1 of the UTF-8 password; only the first 5 hex characters are sent: `GET {BaseUrl}/range/{prefix}` with `Add-Padding: true` (padding lines have count `0` and never match).
2. Response lines `SUFFIX:COUNT` are compared with the remaining 35 characters (case-insensitive); count > 0 means breached and the validator returns error code `PasswordBreached`.
3. Typed `HttpClient`, timeout 2 s (`Identity:Hibp:Timeout`). **Fail open (Q-009):** a timeout, network error or non-success status accepts the password and logs one warning containing only the exception type. The password, its hash and the prefix are never logged.
4. `Identity:Hibp:Enabled=false` skips the check (integration tests set `Identity__Hibp__Enabled=false`).

Error codes are stable; the UI maps them to Spanish messages.

## Sessions and cookies (M2.4)

Code: `src/Modules/Ams.Identity/Auth/` (`AuthSetup`, `SessionService`, `SignInService`).

| Item | Value |
| --- | --- |
| Scheme / cookie | scheme `ams`, cookie `__Host-ams` (`Secure`, `HttpOnly`, `SameSite=Lax`, `Path=/`, no `Domain`) |
| Lifetime | 12 h sliding, browser-session cookie; with "remember me" a persistent cookie of 30 days (also sliding) |
| Claims | `sub` account id, `cid` credential id, `sid` session id, `sst` security stamp; `acting_as` (added per request, never in the cookie) while a guardian acts on a child account ([guardianships](guardianships.md)) |
| Server state | one `identity.sessions` row per sign-in (new session id every time; the cookie only carries the id) |
| Validation | `OnValidatePrincipal` rejects the cookie when the session is revoked or the credential security stamp changed. A positive answer is cached 30 s per session; revoking evicts the entry, so revocation is immediate on this instance |
| `last_seen_at` | updated by the validation at most every 5 minutes (only on the DB path, not on cache hits) |
| API behaviour | challenge and access-denied answer **401/403**, never a redirect |
| `ICurrentUser` | `HttpCurrentUser` reads the account id from `sub` and `ActingAsId` from `acting_as` |

`ISessionService` (internal): `CreateAsync`, `ListAsync`, `RevokeAsync`, `RevokeAllExceptAsync(account, current?)`, `CheckAsync` (active + stamp + acting state; returns `SessionCheck(ActingAsAccountId)` or null), `SetActingAsync`, `ClearActingAsync`. Revoke-all runs on password change (all except the current session), password reset and e-mail change (all). Changing the password also rotates the security stamp; the current cookie is re-issued with the new stamp so the user stays signed in. Sessions idle for more than 31 days are not listed.

The client IP stored in `sessions.ip_hash` is the SHA-256 of the address as resolved by the forwarded-headers middleware (pseudonymised, not anonymous: IPv4 space is small).

### CSRF

Cookie-authenticated requests with an unsafe method (`POST/PUT/PATCH/DELETE` under `/api`) must carry the antiforgery token in the **`X-CSRF-TOKEN`** header, otherwise the API answers `403` with `code: "csrf_invalid"`. Get the token from `GET /api/auth/csrf` (`{ "headerName": "X-CSRF-TOKEN", "token": "..." }`, also sets the `__Host-ams-csrf` cookie, `SameSite=Strict`). The token is bound to the signed-in user, so **fetch a new one after login/register-with-sign-in/logout**. Anonymous requests and safe methods are not checked (login is protected by `SameSite=Lax` plus the JSON-only body). CORS is closed: the browser talks to the API through the same origin (Caddy proxies `/api`).

## Endpoints (M2.5, M2.6)

Mapped by `AuthEndpoints` (`MapGroup`, `TypedResults`, FluentValidation endpoint filter). Errors are ProblemDetails (`application/problem+json`) with a stable `code`; validation errors are `400` with `errors: { field: [code, ...] }` using the codes of [Field rules](#field-rules-identityrules-fluentvalidation) plus `PasswordBreached`, `PasswordTooLong`, `token_required`, `email_unchanged`, `body_required`. Auth responses carry `Cache-Control: no-store`.

| Method and route | Auth | Body | Success | Notes |
| --- | --- | --- | --- | --- |
| `GET /api/altcha/challenge` | no | none | 200 challenge JSON | ALTCHA v1 format |
| `GET /api/auth/csrf` | no | none | 200 `{headerName, token}` | |
| `GET /api/auth/session` | no (reads the cookie when present) | none | **always 200** `{signedIn, showAdminPanel}`, `no-store` | Header of every public page. Visitors get `signedIn: false` instead of a 401, so no error is logged in the browser console (Lighthouse, 2026-12-10). The full profile stays behind `GET /api/me` (401 when signed out) |
| `POST /api/auth/register` | no | `firstName, lastName, email, password, altcha` | **202** `{status:"pending_confirmation"}` | ALTCHA required. Same 202 for an e-mail that already exists. Does not sign in |
| `POST /api/auth/login` | no | `email, password, rememberMe, altcha?, returnUrl?` | 200 `{me, returnUrl}` + cookies, or **200 `{status:"2fa_required", ticket, expiresInSeconds}` with no cookie** when the account has 2FA | `401 invalid_credentials` (`altchaRequired` flag), `401 altcha_required` |
| `POST /api/auth/login/2fa` | no | `ticket, code` | 200 `{me, returnUrl}` + cookies | `401 invalid_ticket`, `401 invalid_two_factor_code` (wrong, replayed, spent recovery code or locked account: same answer). See [Two-step verification](#two-step-verification-m5-totp) |
| `POST /api/auth/close-sessions` | no | `token` | 200 `{status:"sessions_closed"}` | `400 invalid_token`. See [Close all sessions](#close-all-sessions-link-m5) |
| `POST /api/auth/logout` | cookie | none | 204 | revokes the current session |
| `POST /api/auth/confirm-email` | no | `token` | 200 `{status}` | handles `confirm_email` (`email_confirmed`) and `change_email` (`email_changed`) tokens; `400 invalid_token` |
| `POST /api/auth/forgot-password` | no | `email` | **202** always | stricter rate limit |
| `POST /api/auth/reset-password` | no | `token, newPassword` | 200 `{status:"password_reset"}` | password validated before the token is consumed; revokes every session |
| `GET /api/me` | cookie | none | 200 `MeResponse` | `id, username, firstName, lastName, loginEmail, emailConfirmed, contactEmail, birthDate, wcaId, createdAt, roles, showAdminPanel, twoFactorEnabled` (`roles`: web roles from `identity.account_roles`, sorted; `showAdminPanel` = has the `board` role; content editors do not get the button). Login and `PUT /api/me/account` return the same shape |
| `PUT /api/me/account` | cookie + CSRF | `firstName, lastName, contactEmail?` | 200 `MeResponse` | username is fixed; contact e-mail is separate from the login e-mail |
| `POST /api/me/resend-confirmation` | cookie + CSRF | none | **202** `{status:"confirmation_sent"}` | `409 already_confirmed`; `429 resend_too_soon` when a confirmation link was issued less than 2 minutes ago (the registration one counts). Issues a new link to the login e-mail and voids the previous one |
| `PUT /api/me/email` | cookie + CSRF | `newEmail, password` | **202** | `400 invalid_password` (counts as a failed attempt). Mails a confirmation link to the new address and an alert to the old one; the address changes only when the link is confirmed |
| `PUT /api/me/password` | cookie + CSRF | `currentPassword, newPassword` | 204 | revokes other sessions, alert mail |
| `GET /api/me/2fa` | cookie | none | 200 `{enabled, recoveryCodesRemaining}` | |
| `POST /api/me/2fa/setup` | cookie + CSRF | `password` | 200 `{secret, otpAuthUri}` | `400 invalid_password` (counts as a failed attempt), `409 two_factor_already_enabled`. Creates a pending secret; 2FA is not active yet |
| `POST /api/me/2fa/confirm` | cookie + CSRF | `code` | 200 `{recoveryCodes:[10]}` | enables 2FA. `400 invalid_two_factor_code`, `409 two_factor_not_started` / `two_factor_already_enabled` |
| `POST /api/me/2fa/disable` | cookie + CSRF | `password, code` | 204 | code = TOTP or recovery code. `400 invalid_password` / `invalid_two_factor_code`, `409 two_factor_not_enabled` |
| `POST /api/me/2fa/recovery-codes` | cookie + CSRF | `password, code` | 200 `{recoveryCodes:[10]}` | replaces all codes; same errors as disable |
| `GET /api/me/sessions` | cookie | none | 200 `[{id, createdAt, lastSeenAt, userAgent, current}]` | |
| `DELETE /api/me/sessions` | cookie + CSRF | none | 204 | revokes all except the current session |
| `DELETE /api/me/sessions/{id}` | cookie + CSRF | none | 204 / 404 | revoking the current one also clears the cookie |

Confirming a login-e-mail change rotates the security stamp and revokes all sessions: the user signs in again with the new address.

### Close all sessions link (M5)

The alert mails "new device", "password changed" and "login e-mail changed" carry a button/link **"Cerrar todas las sesiones de mi cuenta"** for the case "it was not me".

- The link is `{App:PublicBaseUrl}/cerrar-sesiones?token=...`. It is a **web page** (`web/src/pages/cerrar-sesiones.astro`, island `CloseSessions.tsx`): opening it (GET, which is what mail scanners and link previews do) only shows an explanation and a button; **no state changes on GET**. The API has no GET route for it.
- The button calls `POST /api/auth/close-sessions {token}`: anonymous (the token is the proof; no session needed), under the IP rate limit of the auth group. It consumes the token, revokes **every** session of the account and **rotates the security stamp** (all cookies stop validating at once). The password and 2FA are untouched. Answer `200 {status:"sessions_closed"}`, or `400 invalid_token`.
- Token: `email_tokens` row of purpose `close_sessions` (see [E-mail tokens](#e-mail-tokens-d-008-identityemail_tokens)): 32 random bytes, only the SHA-256 stored, **single use, 24 h** (`EmailTokenService.IssueCloseSessionsAsync`). Unlike the other purposes, issuing one does **not** void older ones: each alert mail keeps a working link. A token of another purpose never works here and vice versa.
- The web page is the one to link to, not the API, so a link preview cannot trigger the action and the confirmation is human.
- Not added to "e-mail change requested" (the request alone changes nothing yet) or "already registered".

### Deactivation for inactivity (board decision 2026-12-12)

- `identity.accounts.deactivated_at` / `reactivated_at`. `AccountDeactivationService`: `DeactivateAsync` (called by the Membership retention job through `IIdentityPrivacyApi.DeactivateForInactivityAsync`) sets `deactivated_at`, revokes every session, audits `account.deactivated` and mails `identity/account-deactivated` with `/reactivar-cuenta?token=...` (purpose `reactivate_account`, **7 days**, single use, a new one voids the older).
- Login: only **after the right password** (no enumeration), a deactivated account gets 403 `account_inactive`; 2FA is not reached.
- `POST /api/auth/reactivation/resend {email, password, altcha?}`: same password check, failure counting, ALTCHA and lockout as the login (401 `invalid_credentials`), 409 `not_inactive`, else 202 `{status:"reactivation_sent"}` and a new link. Rate limits: auth IP group + the forgot-password policy.
- `POST /api/auth/reactivate {token}`: 200 `{status:"account_reactivated"}` (clears `deactivated_at`, sets `reactivated_at`, audits `account.reactivated`) or 400 `invalid_token`. Web page `/reactivar-cuenta` (island `ReactivateAccount.tsx`, personal + noindex).
- `reactivated_at` counts as activity: `FindInactiveAccountsAsync` and `AccountPrivacyState.LastSignInAt` take the later of the last session and the reactivation. `AccountPrivacyState.IsDeactivated` tells the retention job not to warn again.

### Audit rows for the board alerts (M5)

Identity writes through `IAuditLog` (constants in `SecurityAuditActions`): `auth.login_failed` (entity `account`, id = account id; **no id for an unknown e-mail**, and the row is written in both cases so timing and behaviour stay identical), `auth.locked_out` (once, when a failure sets the lockout; also at the 2FA step) and `admin.login` (entity `admin`, data `{firstLogin}`, actor = the admin e-mail, `firstLogin` = the linked account never had a role copied from an admin sign-in; unlinked admins count as first). `data` never holds e-mails, IPs or free text. Test: `LoginAuditTests`.

### Two-step verification (M5, TOTP)

Optional for every member; recommended (text only) for guardians. Standard RFC 6238 TOTP (HMAC-SHA1, 6 digits, 30 s, +-1 step of drift: what Google Authenticator, Aegis, 2FAS and others support), implemented in `Domain/Totp.cs` without a package (RFC test vectors in `TotpTests`). Orchestration in `Auth/TwoFactorService.cs`.

Storage (migration `AddTwoFactor`): `credentials.totp_secret` (Base32, **encrypted** with the Data Protection key ring, purpose `Ams.Identity.credentials.totp_secret`), `credentials.two_factor_enabled` (the column Identity already had), `credentials.totp_last_step` (last accepted time step) and table `identity.recovery_codes` (`account_id`, `code_hash`, `created_at`, `used_at`; only the SHA-256 of the normalised code, unique per account).

Flow:

1. `POST /api/me/2fa/setup {password}`: the current password is required (a stolen session must not be able to enrol its own authenticator and lock the owner out). Generates a pending secret (160 bits) and answers `{secret, otpAuthUri}`; the web shows a **QR code** of the `otpauth://` URI (built in the browser by `lib/client/qr.ts` with `qrcode-generator` 2.0.4, MIT, no dependencies; drawn as an inline SVG path, so no `data:` image and no CSP exception), the key grouped in fours for typing by hand and an `otpauth://` link. 2FA is **not** active yet (login stays single-step). Calling it again before confirming replaces the pending secret.
2. `POST /api/me/2fa/confirm {code}`: a valid code for the pending secret enables 2FA and returns **10 recovery codes** (`XXXX-XXXX-XXXX`, 60 bits from an alphabet without look-alikes). They are shown once; the UI offers copy/download and asks for confirmation that they were saved.
3. Login: `POST /api/auth/login` checks e-mail, password, lockout and ALTCHA as before. With 2FA on it answers `200 {status:"2fa_required", ticket, expiresInSeconds:300}` and **creates no session and no cookie**. The ticket is an authenticated, encrypted, time-limited Data Protection payload (`LoginTicketService`: credential id, security stamp, remember-me, sanitised `returnUrl`, 5 min); a password change or "close all sessions" voids it (stamp). `POST /api/auth/login/2fa {ticket, code}` then verifies a TOTP code **or a recovery code** and signs in (new session row, new-device alert, etc., exactly like a normal login).
4. `POST /api/me/2fa/disable {password, code}`: password and a current TOTP or recovery code; clears secret, flag and all recovery codes. `POST /api/me/2fa/recovery-codes {password, code}` replaces the 10 codes. `GET /api/me/2fa` returns `{enabled, recoveryCodesRemaining}`.

Brute-force protection of the second step:

- Every wrong code (login, confirm, disable, regenerate) is a failed access of the credential: the same **lockout 5 failures / 15 min** as passwords. While locked, `login/2fa` answers the generic `invalid_two_factor_code` even for the right code, and the password step answers the generic `invalid_credentials`.
- The password step does **not** reset the failed-access counter when the account has 2FA (it is reset only by a successful second step). Otherwise knowing the password would allow unlimited code guessing, resetting the lockout on each round.
- `POST /api/auth/login/2fa` is in the auth group (20 requests/min/IP); `/api/me/2fa/*` use the per-account policy (10/min).
- A TOTP code can be used **once** (`totp_last_step`; the update is guarded by the credential's concurrency stamp, so two parallel requests with the same code cannot both succeed). Recovery codes are consumed with an atomic `UPDATE ... WHERE used_at IS NULL`.
- All failures give the same answer (`invalid_two_factor_code`); logs never contain codes, secrets or tickets.

Not built (not required): remember-this-device, WebAuthn. A member who loses both the phone and the recovery codes is helped by the board, see [Board-side account security actions](#board-side-account-security-actions-m5).

### Non-enumeration (Q-001)

- **Register** with an existing e-mail returns the same `202` and body as a new one; the owner gets an "ya tienes una cuenta" mail instead of a confirmation link. The password is validated (length, HIBP) and hashed in both paths so response time does not reveal the e-mail.
- **Login**: unknown e-mail, wrong password and locked account all answer the same `401 invalid_credentials` (a dummy PBKDF2 run equalises timing for unknown e-mails).
- **Forgot password** is always `202`. All security mails are queued and sent by a background worker (`IdentityMailer`), so the response never waits on the mail transport nor depends on whether a mail is sent. The mails are handed to `IEmailService` (persistent queue, Hangfire retries, see [messaging.md](messaging.md)) by a background consumer; a graceful shutdown drains the in-memory hand-over channel first.
- Changing to an e-mail that belongs to someone else answers `202` too and mails that owner.
- Exception: the join flow (`IIdentityApi.RegisterAsync` with sign-in, Membership phase) can tell the user "you already have an account" (Q-001 resolution: always-on ALTCHA and strict IP limits there).

### Login throttling, lockout and ALTCHA

- Lockout: 5 wrong passwords lock the credential for 15 minutes (ASP.NET Identity; see [Passwords](#passwords-m23)). A locked account answers the generic `401` even with the right password.
- Failure counter (`LoginFailureTracker`, in memory, single instance): key = client IP + normalised e-mail, 15-minute window, identical for known and unknown e-mails. From the **3rd failure** the failure response carries `altchaRequired: true` and the next attempts must include a valid `altcha` solution (otherwise `401 altcha_required`, without checking the password, so it neither locks accounts nor leaks anything). A successful login clears the counter.

### Tokens (D-008)

Random 32 bytes (URL-safe base64, 43 chars), only the SHA-256 hex is stored, 1 h, single use. Purposes: `confirm_email`, `reset_password`, `change_email` (carries `new_email`). Links in mails (base `App:PublicBaseUrl`): `/confirmar-correo?token=...` (confirm and e-mail change) and `/recuperar?token=...` (reset). Tokens appear only in those links and never in logs. The web should remove the token from the address bar (`history.replaceState`) after reading it.

### `returnUrl`

Only same-site relative paths are accepted (`ReturnUrl.IsSafe`): must start with a single `/`; no `//` or `/\` prefix, no backslash, no control characters, at most 500 characters. Anything else becomes `/`. `login` echoes the sanitised value as `returnUrl`; the web must apply the same rule before any redirect (and when it builds `?returnUrl=` links itself).

### Rate limiting

Built-in `AddRateLimiter` (fixed windows, `429` ProblemDetails `code: "rate_limited"` with `Retry-After`). Partitioned by the client IP resolved by the forwarded-headers middleware, which trusts `X-Forwarded-For` only from loopback and `ForwardedHeaders:TrustedNetworks` (Caddy's Docker network).

| Policy | Applies to | Default |
| --- | --- | --- |
| `auth-ip` | `/api/auth/*` and `/api/altcha/challenge` | 20 per minute per IP |
| `forgot` | `POST /api/auth/forgot-password` (on top of `auth-ip`) | 5 per hour per IP |
| `auth-account` | `POST /api/me/resend-confirmation`, `PUT /api/me/email`, `PUT /api/me/password` | 10 per minute per account |

### New-device detection

On each login the API reads the long-lived non-authenticating cookie `__Host-ams-device` (random 32 bytes, `HttpOnly`, `Secure`, 1 year; created if missing). Its SHA-256 is looked up in `identity.known_devices` for the account. Unknown device: row inserted and an alert mail is queued ("Nuevo acceso a tu cuenta"), **except** for the account's very first device. The session row stores the same hash in `device_id`. Limits: clearing cookies or using another browser counts as a new device; there is no fingerprinting, by design. The alert mails carry the [close all sessions link](#close-all-sessions-link-m5).

### ALTCHA (M2.6)

`AltchaService` lives in `Ams.SharedKernel/Security/Altcha.cs` (public `IAltchaService`) because registration, join and contact forms all need it. It is a small implementation of the ALTCHA v1 algorithm (no NuGet dependency): `challenge = SHA-256(salt + number)`, `signature = HMAC-SHA256(key, challenge)`, hex; the salt carries `?expires=<unix>`; the widget posts a base64 JSON `{algorithm, challenge, number, salt, signature}`. Verification checks algorithm, expiry (5 min), number range, the signature (constant time), the hash, and **single use** (accepted signatures are remembered in memory until they expire). Required on `register` (and the future join and contact forms), and on `login` after 3 failures. `Altcha:Enabled=false` makes `Verify` accept anything (tests/offline). Without `Altcha:HmacKey` a random key is generated per process (challenges stop validating after a restart; fine for one instance, set the key in staging/production).

### E-mails

Sent through `IEmailService`, then `IEmailTransport`, so the staging allow-list applies. `IdentityEmails` builds `TemplatedEmail`s for the MJML/text templates in `Messaging/Templates/identity/` (wording unchanged). Mails: confirm e-mail, "already registered" notice, reset password, password changed, new device, confirm new e-mail, e-mail change requested (to the old address), e-mail changed (old address), "address already in use" (to the would-be new address), two-step verification reset by the board (`two-factor-reset`).

### Composition

`AddIdentityModule` registers authentication, antiforgery, rate limiter and the services; `MapIdentityEndpoints` maps the routes; `IdentityModule.UseIdentity()` (called from `UseApiPipeline` after forwarded headers/status pages) adds authentication, rate limiter, authorization and the CSRF check. `IIdentityApi.ValidateRegistrationAsync(request)` runs the same validation as registration without creating anything (used by `POST /api/membership/register`, which validates the whole combined form before creating the account). `IIdentityApi.RegisterAsync(request, signIn)` (Contracts) shares the registration code with the endpoint for the future join flow.

Contracts used by Membership (M2.7): `IIdentityApi.GetAgeAsync(accountId)` (age facts, null while the birth date is unknown), `IIdentityApi.SetBirthDateAsync(accountId, date)` (set once; `Locked` when a different date is stored), the static `AgeRules.Describe(birthDate, TimeProvider)` (same code as the internal `AgeCalculator`) and `IdentityValidation` (`TryNormalizeNif`, `TryNormalizeEmail`). See [membership](membership.md).

## Tests

`tests/Ams.Identity.Tests`: HIBP validator with a stub `HttpMessageHandler` (breached, clean, padding, case, timeout, 5xx, disabled) and the Identity/hasher options. `tests/Ams.Api.IntegrationTests/IdentityDataTests.cs` (real PostgreSQL): table set, unique username / `wca_id` / login e-mail / `account_id`, lower-case check, encrypted columns read raw, credential round trip, sequential and concurrent username allocation.

`tests/Ams.Identity.Tests/TwoFactorTests.cs`: TOTP (RFC 6238 vectors, drift window, single use), Base32, recovery codes, login ticket. `tests/Ams.Api.IntegrationTests/TwoFactorEndpointsTests.cs` (setup, confirm, two-step login, replay, recovery codes, lockout, counter not reset by the password, ticket voided by a password change, disable, IP rate limit, secret encrypted and codes hashed in the database), `CloseSessionsTests.cs` (GET changes nothing, POST revokes all sessions signed out, single use, 24 h expiry, other purposes rejected, links in the three alert mails, hashed storage) and `Admin/AdminRecentAuthTests.cs` (roles PUT asks for re-authentication).

`tests/Ams.Identity.Tests/AuthPrimitivesTests.cs`: token hashing, `returnUrl` validation, login failure counter, ALTCHA (valid, expired, tampered, wrong key, replay, disabled). `tests/Ams.Api.IntegrationTests/AuthEndpointsTests.cs` (shared PostgreSQL; a derived host with a capturing `IEmailTransport` and a manual cookie-jar client, `Infrastructure/AuthTestSupport.cs`): cookie flags, register to logout, enumeration equality, lockout, ALTCHA after 3 failures, revoked sessions, password change/reset, e-mail change, CSRF, new-device mail, rate limits.

## Admin people (M4)

`GET /api/admin/people?q=&page=&pageSize=` (search by name, e-mail, username, WCA ID; accent- and case-insensitive; every whitespace-separated token must match), `GET/PUT /api/admin/people/{id}` (identity part of the file; PUT edits first/last name and WCA ID with `version` = PostgreSQL `xmin`, 409 `concurrency_conflict` / `wca_id_taken`) and `POST /api/admin/people/{id}/reveal` (`birthDate`, reason 3-200 chars, writes `sensitive.view`). Search runs raw SQL with `identity.immutable_unaccent()` (wrapper of `unaccent`) and `pg_trgm` GIN indexes (migration `AdminPeopleSearch`, which also creates both extensions). Other modules read people through `IIdentityApi.GetPeopleAsync` (`PersonSummary`). Auth, policies and CSRF: [admin-auth.md](admin-auth.md).

### Board-side account security actions (M5)

For a member who cannot sign in (lost phone and recovery codes, locked account, lost device) or whose WCA link must go. Code: `Admin/AccountSecurity.cs` (`AccountSecurityService`, validators), routes in `Admin/AdminEndpoints.cs`, mails `IdentityEmails.TwoFactorReset` and `IdentityEmails.WcaUnlinkedByBoard`. All routes live under the people group: **board only** (content editors get a plain 403), CSRF as every admin POST, and the four actions need **`recent_auth`** (older sign-ins get `403 reauth_required`; the panel opens its re-authentication modal and retries).

| Route | Body | Result |
| --- | --- | --- |
| `GET /api/admin/people/{id}/security` | none | `{twoFactorEnabled, twoFactorPending, recoveryCodesRemaining, lockedOut, lockedUntil, sessionsActive, wcaLinked}`. Counters and dates only: never the secret, codes or hashes. 404 `not_found` |
| `POST /api/admin/people/{id}/security/2fa-reset` | `{reason, confirm}` | 200 with the new state. `confirm` must equal the user name of the account (400 `confirmation_mismatch`, as the privacy erasure does). 409 `two_factor_not_enabled` when there is neither 2FA nor a pending secret; 409 `cannot_reset_self` when the admin principal is linked to this same account (as erasure refuses `cannot_erase_self`: a stolen admin session must not weaken the member account behind it) |
| `POST /api/admin/people/{id}/security/unlock` | `{reason}` | 200 with the new state. 409 `not_locked` when the account is not locked |
| `POST /api/admin/people/{id}/security/sessions/close` | `{reason}` | 200 with the new state |
| `POST /api/admin/people/{id}/security/wca-unlink` | `{reason}` | 200 with the new state. 409 `wca_not_linked` when the account has no WCA login |

`reason` is mandatory (3-200 characters after trimming, else 400 `reason_required`), as for reveal and export. Effects:

- **Reset 2FA**: same code as the member "Desactivar" (`TwoFactorService.DisableAsync`): removes the TOTP secret (including a pending one), the last used step and all recovery codes; 2FA is off, so the next login needs only the password. Then it revokes every session and rotates the security stamp (also voids any login ticket in flight), issues a close-sessions token and queues the mail `identity/two-factor-reset` ("La junta ha desactivado la verificación en dos pasos de tu cuenta a petición tuya...", the "si no lo has pedido tú, escribe a contacto@speedcubingmadrid.org" line and the [close all sessions link](#close-all-sessions-link-m5), like the other alert mails). The failed-access counter is not touched (use unlock).
- **Unlock**: failed-access counter to 0 and lockout end cleared. Only while the lockout is in force.
- **Close sessions**: same as the member close-sessions link: revokes every session and rotates the security stamp. Password and 2FA are untouched; no mail.
- **Unlink the WCA** (`AccountSecurityService.UnlinkWcaAsync`): works for any WCA account, also a WCA sign-up (which the person cannot unlink alone). Removes the external login, clears `wca_user_id`, `wca_id` and `wca_name`, writes `WcaUnlinked` to the outbox, revokes every session, rotates the security stamp and queues `identity/wca-unlinked-board` with the `/recuperar` link (a linked account has no password; "forgot password" sends a real reset link again once the WCA login is gone). See [WCA account](wca-account.md#unlink).
- **Audit** (`IAuditLog`, entity `account`, id = account id, actor = the admin e-mail): `identity.security.two_factor_reset` `{reason, sessionsRevoked, recoveryCodesDiscarded}`, `identity.security.account_unlocked` `{reason}`, `identity.security.sessions_closed` `{reason, sessionsRevoked}`, `identity.security.wca_unlinked` `{reason, hadWcaId, sessionsRevoked}`. No secrets, codes or e-mails.
- The board must verify the identity of the person **out of band** (video call, call to a phone already on file, in person) before using the reset: whoever controls the mailbox and the password would otherwise bypass the second factor. The panel dialog says so.

Tests: `tests/Ams.Identity.Tests/AccountSecurityTests.cs` (validators, mail model) and `tests/Ams.Api.IntegrationTests/Admin/AdminAccountSecurityTests.cs` (board OK, editor 403, anonymous 401, CSRF, `reauth_required`, reason and typed user name, password-only login after the reset, mail queued, audit rows, unlock, sessions closed, no secret in the state).

### Web roles (`identity.account_roles`)

A member account can carry the web roles `board` and `content_editor` (table `account_roles`: `account_id`, `role`, `granted_at`, `granted_by_email`, `source` = `manual` | `admin_login`; unique per account and role). They exist so the public site can show an "Admin" button to the board (`showAdminPanel` in `/api/me`, true only with `board`); they never authorise anything in the API. See [admin-auth.md](admin-auth.md#web-roles-vs-admin-session).

- `PUT /api/admin/people/{id}/roles` (`board`, CSRF, **`recent_auth`**: older sign-ins get `403 reauth_required` and the panel opens its re-authentication modal and retries) with `{ roles: ["board", "content_editor"], version? }` replaces the set and answers `{ roles }`. Errors: 400 `role_invalid` / `roles_required`, 404 `not_found`, 409 `concurrency_conflict` (only when `version` is sent and stale), 409 `cannot_remove_own_board_role` (the admin session is linked to that account and the new set drops `board`). Audit `identity.person.roles_changed` with `{ added, removed, roles }` (role names only).
- The person file (`GET /api/admin/people/{id}`) and each list item carry `roles`.
- Code: `Admin/AccountRoles.cs` (`AccountRoleService`, `AccountRoleStore`, `UpdateRolesValidator`).

## Panel home pendings

Board only (`board` policy). Code: `Admin/AdminPendings.cs` (`AdminPendingsService`), mapped in `AdminEndpoints`. Functional view: [admin-panel.md](../functional/admin-panel.md). The open deletion requests are not here: they come with the Membership dashboard (`pendingDeletionRequests`).

| Endpoint | What it does |
| --- | --- |
| `GET /api/admin/pendings` | `wcaConflicts` (unreviewed rows of `wca_conflicts`, owner and attempted person), `possibleDuplicates` (groups of live accounts with the same folded first name, last name and birth date, unless every pair is dismissed; `age`, never the birth date), `adultWardsWithoutAccess` (active wards without credential aged 18+, with their guardians). Newest first, at most 50 per list |
| `POST /api/admin/pendings/wca-conflicts/{id}/review` | Sets `reviewed_at` / `reviewed_by_email`; audit `identity.wca_conflict_reviewed`. 404 if unknown |
| `POST /api/admin/pendings/duplicates/dismiss` | `{accountIds}` (2 or more live accounts, else 404): stores every pair in `duplicate_dismissals`; audit `identity.duplicate_dismissed` |

- Birth dates are encrypted (Q-002): accounts (id, names, user name, birth date, created) are loaded once and grouped in memory. Name folding: lower case, no diacritics, single spaces (`AdminPendingsService.Fold`). Accounts without a birth date are never grouped.
- `WcaAccountService.ReportConflictAsync` (every "WCA ID ya vinculado": sign-up, link, ward link, mismatch, nightly WCA ID check) inserts the row with plain SQL so it never saves other tracked changes of the caller; an identical unreviewed row is not repeated.
- Erasure deletes the account's `wca_conflicts` and `duplicate_dismissals` rows (FKs also cascade).
- Tests: `tests/Ams.Api.IntegrationTests/Admin/AdminPendingsTests.cs`; panel unit `lib/pendings.test.ts`; e2e `05-admin` (section titles, editors get 403).
