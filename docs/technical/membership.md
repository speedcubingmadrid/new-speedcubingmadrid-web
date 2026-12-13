# Membership: profile data, guardian data and consents (M2.7)

Membership keeps the personal data that is not part of "who can sign in": NIF, phone, the guardian of a minor and the consent history (D-009). Periods, states and reminders (M3.2/M3.3) are at the end of this page; checkout, webhooks and jobs arrive in M3.4 to M3.6. Schema: [data-model](data-model.md#membership-schema). User view: [consents](../functional/consents.md).

Related: [identity](identity.md) (age rules, cookie/CSRF) · [auditing and logging](auditing-and-logging.md)

## Module boundaries

- Membership references Identity **only through `Ams.Identity.Contracts`**: `IIdentityApi.GetAgeAsync` / `SetBirthDateAsync`, `AgeRules.Describe(birthDate, TimeProvider)` and `IdentityValidation` (NIF/NIE and e-mail checks). The birth date stays encrypted in `identity.accounts`.
- The account id comes from `ICurrentUser` (the `sub` claim of the `ams` cookie). A future guardian "acting as" id (`ActingAsId`) is the subject and the real account is the actor (`given_by_account_id`).
- `IMembershipApi` (public, `Contracts`): `GetProfileAsync`, `UpdateProfileAsync`, `GetConsentsAsync`, `SetConsentAsync`, `SetConsentsAsync` (all or nothing), `SaveGuardianDataAsync`, `KeepGuardianDataAsync`, `DeleteGuardianDataAsync`. Errors are returned as `MembershipResult` with stable codes per field.

## Age rules

All ages use the Europe/Madrid calendar date through `TimeProvider` (29 February birthdays age on 1 March in non-leap years, see [identity](identity.md)).

| Age | Consents | Guardian data |
| --- | --- | --- |
| under 14 | Given by the guardian (art. 7 LOPDGDD): `given_by_guardian = true`. Allowed only after guardian data is saved | mandatory |
| 14 to 17 | Given by the person | mandatory |
| 18 or more | Given by the person | cannot be added; existing data is kept or deleted by the member |

**Reading chosen (no guardianship accounts yet):** until `identity.guardianships` is used (phase 1), the person operating the account of a minor under 14 is taken to be the guardian. They declare the guardian data (`PUT /api/me/guardian-data`) and then answer the consents. The row records `given_by_account_id` = the signed-in account and `given_by_guardian = true`. Nothing in the spec forbids an under-14 account from answering, so the API does not return 403: it returns 400 `guardian_data_required` until the guardian is declared. With phase 1, a guardian's own account answers for the ward (`given_by_account_id` = guardian account, subject = ward).

Birth date: set at registration (`POST /api/membership/register`) or once through `PUT /api/me/profile` (`birthDate`). A different value later returns `birth_date_locked` (the board corrects it). Range: 1900-01-01 to today.

## `profileComplete`

`true` when all hold: the birth date is known; from 18 the person has a NIF (`ConsentPolicy.NifRequired`, board decision 2026-12-12); if the person is under 18, guardian data exists; the `data_processing` box is currently ticked. The phone is optional; the guardian NIF is required and validated when the guardian is saved. This is the minimum before joining (M3).

`guardianDecisionPending` is `true` when the person is 18 or more, guardian data is still stored and they have not chosen "keep".

## Anonymous endpoints (registration)

Defined in `Registration/` (`RegistrationEndpoints`, `RegistrationOrchestrator`, pure `RegistrationValidation`). Membership orchestrates `IIdentityApi` and its own service; no cross-schema access.

| Method and path | Result |
| --- | --- |
| `GET /api/membership/consent-texts` | 200 `[{ type, textVersion, text (Markdown), required }]` in display order, `Cache-Control: public, max-age=300`. No auth |
| `POST /api/membership/register` | Body `{ firstName, lastName, email, password, birthDate (yyyy-MM-dd), guardian: { fullName, nif, email, phone } or null, consents: [{ type, granted, textVersion }], altcha }`. **202** `{ "status": "pending_confirmation" }` (identical to `/api/auth/register`), 400 `altcha_invalid` (ProblemDetails `code`), 400 ValidationProblem, 429. Same rate-limit policy as `/api/auth/*` (`auth-ip`), `Cache-Control: no-store`, no sign-in, no CSRF (anonymous) |

Order of work:

1. ALTCHA (single use) → 400 `altcha_invalid`.
2. **Validate everything, nothing written yet**: `IIdentityApi.ValidateRegistrationAsync` (names, e-mail, password policy incl. breached check; same codes as `/api/auth/register`) plus birth date, guardian and consents. All errors are returned together in one 400.
3. `IIdentityApi.RegisterAsync(..., signIn: false)`.
4. Only on `Created`: `SetBirthDateAsync` → `SaveGuardianDataAsync` (only if under 18) → `SetConsentsAsync(accountId, accountId, ...)` (under 14: stored with `given_by_guardian = true`, reading of Q-015: the person operating the new account is the guardian). `EmailAlreadyRegistered` writes nothing.

Rules: NIF (`nif`, top level) `nif_required` from 18 (`nif_invalid` for any age when given; `PUT /api/me/profile` refuses to leave an adult without one, `POST /api/admin/members/{id}/manual-membership` answers 409 `nif_required`); birth date `birth_date_required`, `birth_date_invalid` (not `yyyy-MM-dd`), `birth_date_too_old` (before 1900), `birth_date_future` (after today in Madrid). Guardian: required under 18 (`guardian: guardian_data_required`), field errors use prefixed names `guardian.fullName`, `guardian.nif`, `guardian.email`, `guardian.phone` with the existing `guardian_*` codes (the top-level `email` is the account's); **ignored** for adults (not stored, no error). Consents: the usual codes plus `data_processing_required` (under `consents`) when `data_processing` is missing or not granted; optional types may be sent with `granted: false` (stored as an explicit "no").

**Partial failure.** Once the account exists, a failure saving birth date, guardian or consents (exception or non-success result) is logged as a warning/error with the account id and the failed step only (never values) and the generic 202 is still returned: the response must not reveal what happened. The user then gets the "complete your profile" alert in `/cuenta` (`profileComplete: false`) and can finish the data. Steps run in order and stop at the first failure.

**Non-enumeration (Q-001).** Created and existing-e-mail answers are byte-identical (status, headers that matter, body). The password is hashed in both Identity paths; the created path does a few extra database writes afterwards, so a very fine timing difference remains possible (the rate limit and ALTCHA bound exploitation). `/api/auth/register` is unchanged and still creates accounts without membership data.

## Endpoints

All under `/api/me`, cookie scheme `ams`, `Cache-Control: no-store`, camelCase JSON. Mutations need the `X-CSRF-TOKEN` header (the Identity pipeline answers 403 `csrf_invalid`). Anonymous: 401. Validation errors: 400 `ValidationProblem` (`errors` = codes per field). No extra rate limit beyond the Identity defaults.

| Method and path | Body | Result |
| --- | --- | --- |
| `GET /profile` | | 200 `{ nif, phone, birthDate, isMinor, isUnder14, profileComplete, guardian: { fullName, nif, email, phone } or null, guardianDecisionPending }` |
| `PUT /profile` | `{ nif, phone, birthDate? }` | 204. `nif` / `phone` null clear the value; `birthDate` (`yyyy-MM-dd`) omitted or null = untouched |
| `PUT /guardian-data` | `{ fullName, nif, email, phone }` | 204; minors only |
| `DELETE /guardian-data` | | 204; adults only, idempotent |
| `POST /guardian-data/keep` | | 204; adults with stored data |
| `GET /consents` | | 200 array, one entry per type in this order: `data_processing`, `telegram`, `photos`, `publish_data`, `newsletter`. Each: `{ type, granted (bool or null), textVersion, text (Markdown), givenAt, givenByGuardian, required, editableByUser }` |
| `PUT /consents` | `{ consents: [{ type, granted, textVersion }] }` | 204. All or nothing |

`editableByUser` is false while answers cannot be accepted: birth date unknown, or under 14 without guardian data. `required` is true only for `data_processing`. Answering the same value with the same text version again writes no new row.

### Error codes

| Field | Codes |
| --- | --- |
| `nif` | `nif_invalid` (DNI/NIE with check letter) |
| `phone` | `phone_invalid` (6-20 characters: digits, spaces, `+ ( ) - .`) |
| `birthDate` | `birth_date_required`, `birth_date_future`, `birth_date_too_old`, `birth_date_locked` |
| guardian `fullName` | `guardian_name_required`, `guardian_name_invalid`, `guardian_name_incomplete` (name and surnames) |
| guardian `nif` | `guardian_nif_required`, `guardian_nif_invalid` |
| guardian `email` | `guardian_email_required`, `guardian_email_invalid` |
| guardian `phone` | `guardian_phone_invalid` |
| `guardian` | `not_a_minor` (saving), `still_minor` (delete/keep), `no_guardian_data` (keep), `guardian_data_required` (under 14 answering consents) |
| `consents` | `consents_required`, `consent_type_unknown`, `text_version_stale`, `consent_duplicate` |
| `body` | `body_required` |

Registration adds: `birthDate`: `birth_date_invalid`; `guardian` and `guardian.*`: see above; `consents`: `data_processing_required`; `altcha_invalid` as ProblemDetails code.

## Consent texts

Versioned Markdown embedded in the assembly: `src/Modules/Ams.Membership/Consents/texts/es/<type>.<version>.md` (resource `consents/es/<type>.<version>.md`). Current version: `v1` (`ConsentTypes.CurrentVersion`). All v1 texts are **drafts** that start with "BORRADOR — pendiente de texto legal (U-11)". To change a text: add `<type>.v2.md` and bump `CurrentVersion`; clients still sending `v1` get `text_version_stale` and must reload. Old files stay so the accepted text can be shown again.

## Audit and logging

Written through `IAuditLog`, never with values: `member.profile_updated` (`fields`: names of what changed), `member.guardian_saved`, `member.guardian_kept`, `member.guardian_deleted`, `consent.changed` (`type`, `granted`, `textVersion`, `byGuardian`; one row per changed answer; entity id = the subject account). Actor, acting-as and IP come from `ICurrentUser`. DTO properties holding NIF, phone, birth date and guardian values are `[Sensitive]` so Serilog masks them. `consents.ip_hash` is a SHA-256 of the client IP.

## Tests

`RegistrationValidationTests` (pure) in `tests/Ams.Membership.Tests` and `RegistrationEndpointsTests` in `tests/Ams.Api.IntegrationTests` (created adult, teen, under 14, existing e-mail identical and writes nothing, validation codes, ALTCHA, rate limit, public texts). `tests/Ams.Membership.Tests`: ages 13, 14, 17, 18 with `FakeTimeProvider`, Madrid date, 29 February, consent policy, text resources, validation. `MembershipEndpointsTests` in `tests/Ams.Api.IntegrationTests`: auth, CSRF, validation, encryption at rest, append-only trigger, minors, keep/delete at 18, audit.

## Periods, states and reminders (M3.2 and M3.3)

Pure rules in `src/Modules/Ams.Membership/Domain` (no database, no clock; `now` is a parameter, calendar days are Madrid days). Schema: [data-model](data-model.md#membership-billing-tables-m32). Stripe side: [stripe](stripe.md). Endpoints, webhooks and jobs that use these rules come in M3.4 to M3.6.

### Periods (`PeriodCalculator`)

- A period is `[starts_at, ends_at)` and lasts **12 months on the Madrid wall clock** (a period started at 10:00 local ends at 10:00 local a year later, across daylight saving changes). Each paid year is its own row; a renewal adds a contiguous row, it does not stretch the previous one.
- Opened by `invoice.paid`: from the **start of the invoice service period** (first invoice line), 12 months long. Manual grant: from the Madrid midnight of the date the board enters. A renewal never starts inside paid time that already exists (`RenewalStart`).
- **29 February:** a period that starts on 29 February ends on **28 February** of the next year (same clamp Stripe uses for yearly anchors). Chains must be computed from the first start (`EndOfPeriod(start, years)`), so 29 Feb 2028 gives 29 Feb 2032 after four years, not a permanent drift to 28 Feb. Spec ambiguity: the spec only says "12 months"; clamping instead of rolling to 1 March keeps Stripe and our dates equal.
- A skipped local time (spring change) moves forward one hour, an ambiguous one (autumn change) takes the first occurrence.
- `closed_at` / `end_cause` (`expired`, `cancelled`, `terminated`): set by the expiry job at the end date or by the board earlier; an early close also truncates `ends_at`. `cause` is how the period started (`join`, `renewal`, `manual`, `migrated`). Deviation from the spec column `cause (alta, renovación, baja, caducidad)`, which mixed starts and ends.

### States (`MembershipStateCalculator`)

Derived, never stored. Inputs: periods, latest subscription (`status`, `cancel_at_period_end`), expiry of an open Checkout.

| State | Rule |
| --- | --- |
| `Member` | inside a paid period (or just after it, when the subscription is about to renew), subscription not failing and not ending (also manual memberships, which have no subscription) |
| `ScheduledCancellation` | inside a paid period and `cancel_at_period_end` or the subscription is `canceled` |
| `PaymentPending` | subscription `past_due`/`unpaid` inside a period, or after the last period while the subscription keeps failing (until Stripe cancels it) |
| `Expired` | had a period that has ended and none of the above (an open Checkout does not change it) |
| `PaymentStarted` | never had a started period and a Checkout session is still open |
| `Registered` | none of the above |

Members are `Member`, `ScheduledCancellation` and `PaymentPending` only. Board decision (2026-12-11): the person **stays a member until Stripe cancels the subscription**, however long the retries configured in the dashboard last (about 3 weeks today), so `PaymentPending` outlives the end date (`SubscriptionFacts.KeepsMembership`). There is no time limit in our code: Stripe decides and the web copies it. As soon as Stripe cancels (or marks it `unpaid`), the period counts as ended at its **original end date**. The `membership-expire` job (M3.6) must therefore not close a period whose account is still `PaymentPending`. A period that has not started yet (manual grant dated in the future) makes nobody a member.

### Reminders (`RenewalReminderPlanner`)

The 04:30 `reminders` job (M3.6) loads facts, asks the planner, queues the mail and stores the "sent" marker (idempotent, at most once each).

- **30-day renewal notice:** due from the day that is 30 Madrid calendar days before the end date until the period ends (a missed run does not lose it), once per period (`membership_periods.renewal_reminder_sent_at`). `AutoCharge` when the subscription is `active`/`trialing` and not cancelling; `Invitation` for scheduled cancellation, cancelled subscription or manual membership. Nothing when a later period already exists, when the renewal is failing (the payment-failed mail covers it), or for non-members.
- **Abandoned payment:** at 24 hours and again at 7 days after the Checkout started (`members.checkout_started_at`, markers `checkout_reminder_24h_sent_at` / `checkout_reminder_7d_sent_at`), "and no more". Reading chosen: if the job was late and both are due only the 7-day one is sent; a reminder more than 7 days past its due time is dropped; never for someone who is already a member. Starting a new Checkout resets the attempt.

### Continuity, 48-hour rule (`MembershipContinuity`)

For the League eligibility (phase 2): a gap of **48 hours or less** between one period ending and the next starting is ignored (exactly 48 h is ignored, 48 h and a minute is a lapse). `Merge` returns continuous spans with ignorable gaps filled, `WasMemberAt` and `ContinuousSince` answer from them. The board-editable `historical_since` is independent of this.

### Recipients (`NotificationRecipientsRule`)

Uses `AgeRules.Describe` from `Ams.Identity.Contracts`: adults get their own mail; minors the guardian's; from 14 with their own access, the guardian and a copy to the member.

### Tests

`tests/Ams.Membership.Tests`: `MembershipStateCalculatorTests`, `PeriodCalculatorTests` (Feb 29, DST), `RenewalReminderPlannerTests`, `MembershipContinuityTests` (48 h boundaries, recipients). `MembershipBillingDataTests` in `tests/Ams.Api.IntegrationTests`: migration, constraints, encryption of `payer_nif`, concurrency token.

## Join, checkout, status and portal (M3.4)

Code: `src/Modules/Ams.Membership/Join/**` (endpoints, `JoinService`, `CheckoutService`) and `Status/**` (`MembershipStateReader`, status endpoints). Stripe is only reached through `IStripeGateway` (see [stripe.md](stripe.md)); the webhook that turns a paid Checkout into a period is described in the billing docs.

### Endpoints

| Method and path | Auth | Result |
| --- | --- | --- |
| `POST /api/membership/join` | anonymous (ALTCHA) or signed in (CSRF) | 200 `{ checkoutUrl, sessionId }` |
| `POST /api/membership/checkout` | signed in + CSRF | 200 `{ checkoutUrl, sessionId }` (resume) |
| `GET /api/membership/session-status?session_id=cs_...` | signed in | 200 `{ status: member / processing / open / expired }` |
| `GET /api/me/membership` | signed in | 200 membership summary (below) |
| `POST /api/membership/portal` | signed in + CSRF | 200 `{ url }` (Stripe Customer Portal) |

All answers are `Cache-Control: private, no-store`. Errors are ProblemDetails with a `code`; validation errors are ValidationProblem (`errors` = `{ camelCaseField: [code] }`) with the same codes as `/api/membership/register` (`RegistrationValidation`).

| Status and `code` | When |
| --- | --- |
| 400 `altcha_invalid` | anonymous join without a valid ALTCHA |
| 400 validation | invalid account, birth date, guardian or consents (`text_version_stale`, `data_processing_required`, ...) |
| 404 `not_found` | session-status: unknown, malformed, or someone else's session |
| 409 `account_exists` | anonymous join with an e-mail that already has an account (nothing is written) |
| 409 `already_member` | state is member, scheduled cancellation or payment pending (checked before any write) |
| 409 `profile_incomplete` | checkout without birth date, guardian (minor) or granted `data_processing` consent; also a profile step that failed after the account was created |
| 409 `no_customer` | portal without a Stripe customer |
| 429 `rate_limited` | policy `membership-join` (`Membership:Join:RateLimitPerHour`, default 5): per IP when anonymous, per account when signed in |
| 502 `payment_provider_unavailable` | Stripe failed; account and profile stay, the member resumes with `/checkout` |

### Join

Two shapes, chosen by the session:

- **Anonymous**: `{ firstName, lastName, email, password, birthDate, guardian, consents: [{ type, granted, textVersion }], altcha }`. ALTCHA is always required. Everything is validated first, then `IIdentityApi.RegisterAsync(signIn: true)` creates the account and the response sets the session cookie. Birth date, guardian and consents are stored (under 14: the account answers as the guardian, Q-015). An existing e-mail gives 409 `account_exists` (join-flow reading of Q-001; the owner still gets the "already registered" mail from Identity).
- **Signed in**: `{ birthDate?, guardian?, consents }`. A missing `birthDate` or `guardian` means "already stored". The birth date is only taken when none is stored (a stored one is locked and the body value ignored); guardian data only for a minor without it; consents are always recorded and must include granted `data_processing`. If the stored data is still incomplete the normal validation errors come back (e.g. `birthDate: birth_date_required`).

Then `CheckoutService` runs (shared with `/checkout`):

1. State from `MembershipStateReader`; members get 409 `already_member`.
2. Profile must be complete (`IMembershipApi.GetProfileAsync`), else 409 `profile_incomplete`.
3. If `members.checkout_session_id` points to a Stripe session that is `open`, belongs to the account and expires in more than 10 minutes, it is reused.
4. Otherwise the Stripe customer is reused from `members.stripe_customer_id` or created once (e-mail and name of the guardian when the member is under 18, else of the account; metadata `account_id`; stored immediately), and a subscription Checkout is created with `client_reference_id = account_id`, metadata `{ kind: "membership", account_id }`, success URL `{App:PublicBaseUrl}/hazte-socio/gracias?session_id={CHECKOUT_SESSION_ID}` and cancel URL `{App:PublicBaseUrl}/hazte-socio?step=pago`.
5. `checkout_session_id` and `checkout_started_at` are stored, both reminder columns reset, audit `membership.checkout_started`.

The Identity contract gained `IIdentityApi.GetContactAsync` (name and e-mail of an account) for the customer data.

### Status reader

`MembershipStateReader.ReadAsync(accountId)` loads the member row, all periods and the latest subscription, builds `MembershipFacts` (open checkout = `checkout_session_id` set and started less than 24 h ago) and runs `MembershipStateCalculator`. It returns a `MembershipSnapshot` (state, member, periods, subscription).

### `GET /api/me/membership`

`{ state, isMember, historicalSince, currentPeriod: { startsAt, endsAt } or null, renewsAutomatically, canResumePayment, canManagePayment, paymentInGuardianName, cancelAtPeriodEnd, hasSubscription, payments: [{ paidAt, amount, currency, status, refundedAmount, receiptUrl }] }`.

- `state`: `registered`, `payment_started`, `member`, `scheduled_cancellation`, `payment_pending`, `expired`.
- `historicalSince`: `members.historical_since`, else the Madrid date of the earliest period start, else null.
- `renewsAutomatically`: member and the subscription is `active`/`trialing` without `cancel_at_period_end`.
- `canResumePayment`: not a member and the profile is complete. `canManagePayment`: a Stripe customer exists.
- `hasSubscription`: the latest subscription is live (status not `canceled`, `incomplete`, `incomplete_expired`); false for members paid by other means. `cancelAtPeriodEnd`: that live subscription is scheduled to end. The web uses both to choose between "cancel", "keep my membership" and "write to the board".
- `payments`: kind `membership`, status not `failed`, newest first, at most 20.

### Self-service cancel and reactivate (menu round)

`SelfService/`: `POST /api/membership/cancel` and `POST /api/membership/reactivate` (signed in, CSRF, `private, no-store`; the subject is the acted-on account like the other `/api/membership` endpoints).

- **Cancel** needs a live Stripe subscription that is not already scheduled to end. It calls `CancelSubscriptionAsync(AtPeriodEnd)` and answers `200 { endsAt }` (end of the open period). 409 `no_subscription` (manual member, cancelled or no subscription: the page tells them to write to the board), 409 `already_cancelling`, 502 `payment_provider_unavailable`.
- **Reactivate** calls `ResumeSubscriptionAsync` (`cancel_at_period_end=false`) and answers `200 { renewsAt }`. 409 `not_cancelling` when there is no scheduled end (also for manual members, a cancelled subscription, or a period end already passed), 502 as above.
- **Local row and mail**: after Stripe answers, the endpoint hands an in-process `customer.subscription.updated` event with its own id (`evt_self_...`) to `StripeWebhookProcessor`, which re-reads the subscription from Stripe, refreshes `subscriptions` and queues `cancellation-scheduled` / `reactivated`. The real webhook that follows finds the row already changed and sends nothing, so the mail goes out exactly once (this is also the path in simulator mode, where no webhook exists). If the in-process refresh fails the error is logged and the real webhook reconciles later.
- **Audit**: `membership.self_cancel_scheduled` (`endsAt`) and `membership.self_reactivated` (`renewsAt`), entity `member`, no personal values.
- Tests: `tests/Ams.Api.IntegrationTests/Membership/SelfServiceTests.cs`.

### Session status

Cheap path first: if the DB says the caller is a member the answer is `member` without calling Stripe. Otherwise the session is read from Stripe; it must exist and its `client_reference_id` must be the caller (else 404 `not_found`). `complete` maps to `processing` (paid, webhook not applied yet), `expired` to `expired`, anything else to `open`.

### Portal

Creates a Customer Portal session for `members.stripe_customer_id` (409 `no_customer` when none). With the simulator the fake gateway returns a simulator URL.

### Tests

`tests/Ams.Api.IntegrationTests/Membership/Join*.cs` run on a derived host with a recording `FakeStripeGateway`; membership is simulated by inserting `membership_periods`/`subscriptions`/`payments` rows directly.
