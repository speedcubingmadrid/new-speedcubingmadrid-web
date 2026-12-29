# Guardianships (phase 1b)

Parents and legal guardians manage the accounts of their minor children. Functional view: [accounts.md](../functional/accounts.md#children-and-guardians) and [admin-panel.md](../functional/admin-panel.md). Code: `src/Modules/Ams.Identity/Guardians/` (`GuardianshipService`, `GuardianEndpoints`).

## Model

- `identity.guardianships` (existing table): one row per `(guardian_account_id, ward_account_id)`; `status` is `active` or `ended` (`invited` is not used: invitations live in `email_tokens`), `since`, `until`, `ended_reason` (`left`, `removed`, `board`), `added_by` (`null` = a guardian, otherwise the board member). Unique while not ended. No cross-schema FKs.
- A **child account without its own access** is an `accounts` row with **no `credentials` row**: it cannot sign in. `AccountMailInfo.HasOwnAccess` and `MeResponse.HasOwnAccess` expose it.
- **Invitations** reuse `identity.email_tokens` (hash stored, raw token only in the mail link), 7 days, single use:
  - `guardian_invite`: `account_id` = ward, `new_email` = invited address. Accepting needs a signed-in adult; the token is the proof, so the account e-mail need not match.
  - `ward_access`: `account_id` = ward, `new_email` = the child's address (becomes its login e-mail, confirmed because the link reached it).
  - A new invitation for the same ward, purpose and address voids the older ones (`IssueInvitationAsync`); `PeekAsync` checks a token without consuming it (the anonymous info endpoints).
- `sessions.acting_as_account_id` (uuid, nullable, FK to `accounts` with `ON DELETE SET NULL`, index) — migration `20261229183354_AddGuardianshipActingAs`.

## Acting on a child's account

```mermaid
sequenceDiagram
  participant B as Browser
  participant A as API
  participant DB as identity
  B->>A: POST /api/me/acting-as {accountId}
  A->>DB: guardianship active? set sessions.acting_as_account_id, accounts.last_acting_account_id
  A-->>B: MeResponse of the child (actor = guardian)
  B->>A: any request (session cookie)
  A->>DB: SessionService.CheckAsync: session + stamp + acting allowed?
  A-->>A: claim acting_as added (or the column cleared when the guardianship ended)
```

- The cookie and `sub` always stay the guardian's own account. The acting state is **server-side** (`sessions.acting_as_account_id`); `SessionCookieValidator` adds the `acting_as` claim on each request after `SessionService.CheckAsync` re-checks that the guardianship is still active (cached together with the stamp check; an ended guardianship clears the column, so removal takes effect at once).
- `ICurrentUser.ActingAsId` / `Caller.Subject` = the account the request acts on. Membership, consents, profile, `GET/PUT /api/me` and checkout already use the subject; the audit log stores both actor and `acting_as`.
- **Own-account only** routes carry `.RequireOwnAccount()` (`Ams.SharedKernel.Security.OwnAccountOnly`): e-mail and password change, resend confirmation, 2FA, sessions, WCA, data export and deletion request. While acting they answer 409 `acting_as_ward`.
- A new sign-in starts acting on `accounts.last_acting_account_id` when that guardianship is still active ("the last child opens at the next sign-in").
- `GET /api/auth/session` returns `actingName` (child's first name) and `hasWards` for the header; the browser caches them with the rest of the header state (`ams.header.v3`, 3 minutes) and the switch clears that cache.

## Rules

| Rule | Error code |
| --- | --- |
| Ward must be under 18 (unknown birth date allowed for existing accounts, never for new children) | `ward_adult` |
| A known minor cannot be a guardian | `guardian_minor` |
| At most 10 active wards per guardian (`MaxWards`) | `too_many_wards` |
| No self-guardianship and no cycles (a ward cannot tutor its guardian) | `guardianship_cycle` |
| Already an active guardian | `already_guardian` |
| Removing or leaving may not orphan a minor (or unknown age) without own access with a single guardian (`WouldOrphanAsync`) | `last_guardian` |
| Own access only once; the address must not be another account's login e-mail | `has_own_access`, `email_taken` |
| Expired, used or unknown link | `invalid_token` |
| Caller is not an active guardian of that ward | `not_guardian` (403) |

The board (`BoardEndAsync`) may end any guardianship, even the last one; the panel warns and flags a minor with no active guardian. Retention: `FindInactiveAccountsAsync` skips accounts that are the ward of an active guardianship.

## Endpoints

| Route | Notes |
| --- | --- |
| `GET /api/me/wards` | Own account: active wards (name, user name, age, `hasOwnAccess`) and who tutors me |
| `POST /api/me/wards` | `{firstName, lastName, birthDate}` creates the child account (no credentials) + guardianship |
| `GET /api/me/wards/{id}/guardians` | Guardians, pending invitations, own access state |
| `POST /api/me/wards/{id}/guardians` | `{email}` invites another guardian (mail) |
| `DELETE /api/me/wards/{id}/guardians/{guardianId}` | Remove another guardian or leave (self) |
| `DELETE /api/me/wards/{id}/invitations/{invitationId}` | Cancel a pending invitation |
| `POST /api/me/wards/{id}/access` | `{email}` sends the own-access link to the child |
| `POST /api/me/acting-as` | `{accountId}` (a ward) or `{accountId: null}` (back); answers `MeResponse` |
| `POST /api/me/guardian-invitations/accept` | `{token}` with the signed-in own account |
| `GET /api/auth/guardian-invitations?token=` | Anonymous: the ward's name for the accept page |
| `GET /api/auth/ward-access?token=` / `POST /api/auth/ward-access` | Anonymous: the address, then `{token, password}` (HIBP-checked) creates the credential and signs the child in |
| `GET/POST /api/admin/people/{id}/guardianships`, `POST .../{guardianshipId}/end` | Board ([admin-panel](admin-panel.md)): list, add by user name, end; reason + recent sign-in |

Invitations, own access and accept use the per-account auth rate limit (creating children is capped by `MaxWards`); the anonymous `/api/auth` routes the per-IP one. Audit actions: `identity.ward_created`, `guardian_invited`, `guardian_invitation_cancelled`, `guardian_added`, `guardian_ended`, `ward_access_invited`, `ward_access_created`, `acting_switched` (entity = the ward). Mails: templates `identity/guardian-invitation`, `guardian-added`, `guardian-removed`, `ward-access-invitation` ([emails](../functional/emails.md#children-and-guardians)).

## Web

- `web/src/lib/client/guardians.ts`: types, Spanish error texts, `switchAccount()` (POST acting-as, clear header cache, go to `/cuenta`).
- Mi cuenta tab **Hijos y tutores** (`GuardiansPanel.tsx`): own view (children, add child) or child view (guardians, invitations, own access). While acting, `AccountApp` hides Acceso and Mis datos and shows the "Estás gestionando la cuenta de..." banner; the header menu (`SiteNav.tsx`) shows "Cuenta de *X*" and "Volver a mi cuenta".
- Pages `/tutela` (`AcceptGuardianship.tsx`) and `/acceso-propio` (`OwnAccessForm.tsx`): personal (no micro-cache, `no-store`) and disallowed in `robots.txt`.

## Tests

- Integration: `tests/Ams.Api.IntegrationTests/GuardianshipTests.cs` (create and act, last child at sign-in, minors only, invitation accept/cancel, last guardian, removal stops acting, own access, board list/add/cycle/end).
- Web unit: `guardians.test.ts`, `header-state.test.ts`. Panel unit: `guardianships.test.ts`.
- E2E: `e2e/tests/10-guardians.spec.ts` (add child, act, second guardian accepts, own access).

## Not yet (PR 2)

"Para un hijo" in the join wizard, membership mails to every guardian, what happens at 18, a guardian linking the WCA for a child.
