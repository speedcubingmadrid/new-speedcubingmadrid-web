# Guardianships (phase 1b)

Parents and legal guardians manage the accounts of their minor children. Functional view: [accounts.md](../functional/accounts.md#children-and-guardians) and [admin-panel.md](../functional/admin-panel.md). Code: `src/Modules/Ams.Identity/Guardians/` (`GuardianshipService`, `GuardianEndpoints`).

## Model

- `identity.guardianships` (existing table): one row per `(guardian_account_id, ward_account_id)`; `status` is `active` or `ended` (`invited` is not used: invitations live in `email_tokens`), `since`, `until`, `ended_reason` (`left`, `removed`, `board`, `adult`), `added_by` (`null` = a guardian, otherwise the board member). Unique while not ended. No cross-schema FKs.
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
- `accounts.has_children` ("Tengo hijos", D-077): shows the Mi cuenta tab. Set by `PUT /api/me/has-children` and automatically whenever the account becomes a guardian (add a child, accept an invitation, board); the migration sets it for existing guardians. `GET /api/me` returns `hasChildren` (the flag or an active ward) and `hasGuardians` (someone tutors the account); the web shows the tab when either is true or while acting.
- `GET /api/auth/session` returns `actingName` (child's first name) and `hasWards` (true when `accounts.has_children` is set or the person tutors someone: the header then links "Hijos y tutores") for the header; the browser caches them with the rest of the header state (`ams.header.v3`, 3 minutes) and the switch clears that cache.

## Rules

| Rule | Error code |
| --- | --- |
| Ward must be under 18 (unknown birth date allowed for existing accounts, never for new children) | `ward_adult` |
| A known minor cannot be a guardian | `guardian_minor` |
| At most 10 active wards per guardian (`MaxWards`) | `too_many_wards` |
| No self-guardianship and no cycles (a ward cannot tutor its guardian) | `guardianship_cycle` |
| Already an active guardian | `already_guardian` |
| Removing or leaving may not orphan an account without own access (any age: an adult ward without own access still depends on its guardians) with a single guardian (`WouldOrphanAsync`) | `last_guardian` |
| Ending one's own guardianships needs 18 or more (`EndAsAdultAsync`) | `not_adult` |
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
| `PUT /api/me/has-children` | `{hasChildren}` "Tengo hijos" (own account only). 409 `guardian_minor` for a minor, 409 `has_wards` when clearing it while tutoring someone |
| `POST /api/me/guardians/end` | Own account only, 18+: ends every guardianship over the caller's account (reason `adult`), mails the guardians, clears their acting state |
| `GET /api/me/ward-wca`, `POST .../link` `{password}`, `GET/DELETE .../link/pending`, `POST .../link/confirm` | Only while acting (else 409 `not_acting`): a guardian links the WCA of a child without own access ([below](#wca-for-a-child)) |
| `POST /api/me/acting-as` | `{accountId}` (a ward) or `{accountId: null}` (back); answers `MeResponse` |
| `POST /api/me/guardian-invitations/accept` | `{token}` with the signed-in own account |
| `GET /api/auth/guardian-invitations?token=` | Anonymous: the ward's name for the accept page |
| `GET /api/auth/ward-access?token=` / `POST /api/auth/ward-access` | Anonymous: the address, then `{token, password}` (HIBP-checked) creates the credential and signs the child in |
| `GET/POST /api/admin/people/{id}/guardianships`, `POST .../{guardianshipId}/end` | Board ([admin-panel](admin-panel.md)): list, add by user name, end; reason + recent sign-in |

Invitations, own access and accept use the per-account auth rate limit (creating children is capped by `MaxWards`); the anonymous `/api/auth` routes the per-IP one. Audit actions: `identity.ward_created`, `guardian_invited`, `guardian_invitation_cancelled`, `guardian_added`, `guardian_ended`, `ward_access_invited`, `ward_access_created`, `acting_switched` (entity = the ward); `identity.wca_linked` with `byGuardian` for a guardian's WCA link. Mails: templates `identity/guardian-invitation`, `guardian-added`, `guardian-removed` (also `by_adult`), `ward-access-invitation`, `ward-adult` ([emails](../functional/emails.md#children-and-guardians)).

## Notices to every guardian

`GuardianAudience` (Identity) decides who gets the notices of an account, following the spec ("Los avisos de la cuenta de un menor llegan a todos sus tutores y, si tiene 14 años o más y acceso propio, también a él"):

- **Membership mails** (`MembershipMailer.ResolveAsync`): for a minor, every active guardian with its own sign-in (`AccountMailInfo.GuardianEmails`, login e-mails) **plus** the guardian e-mail declared in the member data, de-duplicated; the minor also gets a copy from 14 on with own access (unchanged `NotificationRecipientsRule`). Adults: their own address.
- **Identity notices about the account** (`GuardianAudience.ForAccountAsync`): "Ya tienes WCA ID" of a minor goes to its guardians as "*X* ya tiene WCA ID" (`ward_name` in the template), plus the minor from 14 on with own access.

## At 18

```mermaid
flowchart LR
  J[Daily job ward-adult-notice 09:00] -->|turned 18 in the last 7 days, active guardianship| M[Mail identity/ward-adult]
  M --> P[The person, if it has own access]
  M --> G[Every guardian]
  P -->|Mi cuenta > Hijos y tutores > Terminar las tutelas| E[POST /api/me/guardians/end]
  E --> X[Guardianships ended, reason adult; guardians mailed]
```

- Hangfire job `ward-adult-notice` (`IIdentityJobs.NotifyAdultWardsAsync`, every day at 09:00 Madrid). Birth dates are encrypted, so the wards with an active guardianship are loaded and filtered in memory (`TurnedAdultWithin`: the 18th birthday fell in the last `AdultNoticeWindowDays` = 7 days, which covers missed runs). Each mail has the deduplication key `ward-adult:{ward}:{recipient}`, so the days of the window never repeat it.
- Text: to the person, "Terminar las tutelas" in Mi cuenta; to a guardian, either "it will end when *X* confirms" (own access) or "give *X* own access" (none).
- Nothing ends by itself: the adult confirms (`POST /api/me/guardians/end`, `WardsResponse.CanEndGuardianships`), or the board ends them in the panel. The guardians keep acting until then.

## WCA for a child

A guardian acting on a child **without own access** links the child's WCA account (`WcaWardEndpoints`, `WcaAccountService.LinkWardAsync`):

1. `POST /api/me/ward-wca/link {password}` checks the **guardian's** password and starts the OAuth flow in mode `LinkWard` (`__Host-ams-wca` cookie with the ward id and the guardian's security stamp).
2. The callback requires the session to be still acting on that child, keeps the WCA account as pending (same `__Host-ams-wca-link` cookie, keyed by the ward id) and redirects to `/cuenta?tab=hijos&wca=confirm`.
3. `POST /api/me/ward-wca/link/confirm` links it: `WcaUserId`, `WcaId`, `WcaName` and an `external_logins` row with `had_password = false` on the child; same conflict checks and board mail as the own link. No credential, password or session is touched; the guardianships do not change.

The child gets no sign-in from it: a WCA sign-in for that WCA account answers `wca_no_own_access` until a guardian gives the child own access. Own access then also enables the WCA sign-in and sets `had_password = true` (the child may unlink it with its password). A child with own access links the WCA itself (409 `has_own_access`). The board's WCA unlink works on a child without credentials too (nothing to close or mail).

## Hazte socio for a child

No new endpoint: the join and checkout endpoints already act on the subject (`ActingAsId ?? AccountId`). Hazte socio on the own account is always for oneself (user decision D-077: a choice there confused adults joining for themselves). "Hacerle socio" in the list of children switches the session to the child (`switchAccount(id, '/hazte-socio')`) and the wizard loads for it. `JoinService.JoinSignedInAsync` records the consents as given by the guardian (the actor), and the Stripe customer is in the guardian's name (the guardian data of a minor), as for any minor.

## Web

- `web/src/lib/client/guardians.ts`: types, Spanish error texts, `switchAccount()` (POST acting-as, clear header cache, go to `/cuenta`).
- Mi cuenta tab **Hijos y tutores** (`GuardiansPanel.tsx`, shown by `showsGuardiansTab` in `account-tabs.ts`): own view (who tutors me, "Terminar las tutelas" from 18 and, with "Tengo hijos", the children with "Entrar en su cuenta" / "Hacerle socio" and the add form) or child view (guardians, invitations, own access, the child's WCA account `WcaWardSection`).
- "Tengo hijos" checkbox: `DataPanel.tsx` (`HasChildrenField`, saved on change).
- Hazte socio (`JoinWizard.tsx` + `membership/JoinFor.tsx`): while acting, the "Estás haciendo socio a *X*" notice with "Volver a mi cuenta". While acting, `AccountApp` hides Acceso (and `MyDataPanel` hides the export and erasure) and shows the "Estás gestionando la cuenta de..." banner; the header menu (`SiteNav.tsx`) shows "Cuenta de *X*" and "Volver a mi cuenta".
- Pages `/tutela` (`AcceptGuardianship.tsx`) and `/acceso-propio` (`OwnAccessForm.tsx`): personal (no micro-cache, `no-store`) and disallowed in `robots.txt`.

## Tests

- Integration: `tests/Ams.Api.IntegrationTests/GuardianshipTests.cs` (create and act, "Tengo hijos" and why it cannot be cleared or ticked by a minor, last child at sign-in, minors only, invitation accept/cancel, last guardian, removal stops acting, own access, board list/add/cycle/end, the 18th birthday notice and "Terminar las tutelas", an adult ward without own access keeps its last guardian, notices to every guardian) and `GuardianWcaTests.cs` (a guardian links a child's WCA; the child cannot sign in with it yet; the nightly WCA ID mail reaches the guardian; a child with own access links it itself).
- Unit: `GuardianAdultWindowTests` (the 7-day window of the 18th birthday). Web unit: `guardians.test.ts`, `header-state.test.ts`, `wca.test.ts`. Panel unit: `guardianships.test.ts`.
- E2E: `e2e/tests/10-guardians.spec.ts` (tick "Tengo hijos", add child, act, second guardian accepts, own access, "Hacerle socio").
