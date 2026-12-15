# Membership billing: webhooks, periods, expiry, simulator

How Stripe events become membership periods and payments (M3.5), the nightly `membership-expire` job and the local Stripe simulator. Code: `src/Modules/Ams.Membership/Billing`, `Simulator`, pure rules in `Domain/BillingPlanner.cs`.

Related: [membership](membership.md) (states, join, status) · [stripe](stripe.md) (gateway, fake) · [data-model](data-model.md#membership-schema) · [local-development](local-development.md#stripe-simulator-no-stripe-account-needed)

## Webhook pipeline

`POST /webhooks/stripe` (outside `/api`, so no CSRF; no session; Caddy already routes `/webhooks/*` to the API). It reads the raw body (max 1 MB), verifies `Stripe-Signature` through `IStripeGateway.ConstructWebhookEvent` and hands the event to `StripeWebhookProcessor`, which is also what the simulator calls in-process.

```mermaid
sequenceDiagram
    participant S as Stripe
    participant E as POST /webhooks/stripe
    participant P as StripeWebhookProcessor
    participant DB as membership schema
    participant G as IStripeGateway
    S->>E: event + Stripe-Signature
    alt bad or missing signature
        E-->>S: 400 invalid_signature (log line, no payload)
    end
    E->>P: ProcessAsync(event)
    P->>DB: INSERT stripe_events ON CONFLICT DO NOTHING
    P->>DB: BEGIN, advisory lock on the event id
    alt processed_at is set
        P-->>E: duplicate
        E-->>S: 200
    end
    P->>G: re-fetch subscription / invoice / charge
    P->>DB: apply change (payment, period, subscription, outbox)
    P->>DB: processed_at = now, COMMIT
    E-->>S: 200 {status}
    Note over P,S: any exception: ROLLBACK, stripe_events.error = message, 500; Stripe retries the same event id and it is processed again
```

Rules:

- **Idempotency**: `stripe_events.id` is Stripe's event id. A processed id answers 200 `duplicate` and does nothing. An id that exists but is not processed (an earlier attempt failed) is processed again. A per-event advisory lock serialises concurrent deliveries. A second event id for the same invoice (Stripe "resend") finds the payment by `stripe_invoice_id` and does nothing (`already_applied`).
- **Never trust the payload**: every handler re-reads the subscription, invoice or charge from Stripe by id, so delivery order does not matter. A re-fetch that returns 404 is an error (500, retried).
- **One transaction** per event: payment, period, subscription, member columns, outbox rows and `processed_at` commit together or not at all.
- **Routing**: an event whose object carries `metadata.kind` other than `membership` is stored and marked processed (`ignored`). Invoice and charge events carry no kind, so the `kind` of the re-fetched subscription decides. Unhandled event types are stored and ignored.
- **Unknown account** (`account_id` missing, not a GUID, or not an existing account per `IIdentityApi.GetContactAsync`): the event is marked processed with `error = unknown_account`, a warning is logged, the answer is 200.
- **Bad signature** answers 400 `invalid_signature`; a log line per request, and at most **one `webhook.rejected` audit row per 10 minutes** carrying the count since the previous row (throttled because the endpoint is public; read by the board security alert job, see [security](security.md)). Missing `Stripe:WebhookSecret` answers 500 `webhook_not_configured`.
- Responses: 200 `{ "status": "processed" | "duplicate" | "ignored" | "unknown_account" }`, 400, 413 `payload_too_large`, 500 `processing_failed` (ProblemDetails with `code`).

## Handlers as implemented

| Event | Effect |
| --- | --- |
| `checkout.session.completed` | Re-reads the session. Sets `members.stripe_customer_id` if empty, clears `members.checkout_session_id` when it is this session and the session is `complete`, upserts the `subscriptions` row. |
| `checkout.session.expired` | Recorded only (the abandoned-checkout reminders come from the `reminders` job). |
| `invoice.paid` | Upserts the subscription (clears `last_payment_failed_at`), then if no payment exists for the invoice: inserts the `payments` row and a `membership_periods` row (see below), sets `members.level/source/historical_since` if empty, clears `checkout_session_id`, writes `MembershipStarted` or `MembershipRenewed` to the outbox. Zero-amount invoices (invitation trials) and non-paid invoices are ignored. |
| `invoice.payment_failed` | Upserts the subscription (Stripe status `past_due`) and sets `last_payment_failed_at`. The state calculator then reports `payment_pending`. |
| `customer.subscription.updated` / `.deleted` | Upserts status, `cancel_at_period_end`, `current_period_end`, `ended_at` from the re-fetched subscription. A toggle of `cancel_at_period_end` queues `cancellation-scheduled` (with the end date) or `reactivated` (key = event id). The period is **never** closed here: `membership-expire` does it at its original end. |
| `charge.refunded` | If a payment exists for the charge: `refunded_amount` = Stripe's refunded amount (capped at gross), status `partially_refunded` or `refunded`. Does not end the membership (board decision). A charge we never recorded is ignored. |

E-mails queued by the handlers (keys and details in [Notifications](#notifications-m39)): `welcome` / `renewal-receipt` (`invoice.paid`), `payment-failed`, `cancellation-scheduled`, `reactivated`. They are queued before the transaction commits and keyed by stable Stripe ids, so a Stripe retry after a rollback never sends twice.

## Applying a paid invoice

- **Payment** (field mapping, rounding, refunds, open fiscal questions: [payments-fiscal-data.md](payments-fiscal-data.md)) (`source = stripe`, `kind = membership`): gross from the charge (invoice `amount_paid` if there is no charge), Stripe fee and net from the balance transaction, currency, tax amount (and rate when tax > 0), payer name (charge billing name, else invoice customer name), receipt number/URL (charge, else invoice number / hosted invoice URL), `paid_at` = invoice paid time. Amounts are euros with 2 decimals.
- **Period** (`BillingPlanner.PlanPeriod`): start = invoice service period start, pushed to the end of any paid time that already exists (`PeriodCalculator.RenewalStart`) so periods never overlap; end = `PeriodCalculator.EndOfPeriod(start)` (12 months on the Madrid calendar, not Stripe's period end; they differ by at most an hour around DST changes, which the 48 h continuity rule absorbs). `cause = renewal` when `billing_reason = subscription_cycle` or the new period continues an earlier one (gap <= 48 h), otherwise `join`. `membership_periods.payment_id` points to the payment.
- **Outbox**: `MembershipStarted(AccountId, PeriodStartsAt, PeriodEndsAt)` for a join, `MembershipRenewed(...)` for a renewal, in `Contracts/MembershipEvents.cs`, written in the same transaction (`OutboxMessage.From`) to `membership.outbox_messages`.

## `membership-expire` job

Hangfire recurring job `membership-expire`, 01:00 Europe/Madrid (`MembershipJobs.ExpireCron`, default queue), registered next to `sync-competitions` in `HangfireSetup`. Entry point: `IMembershipJobs.ExpirePeriodsAsync`. For every open period (`closed_at IS NULL`) with `ends_at <= now`, per account and in one transaction each (`BillingPlanner.DecideExpiry`):

| Situation | Action |
| --- | --- |
| A later period starts within 48 h of this end | `closed_at = now`, no cause, no event (renewed) |
| Latest period, subscription `past_due` (Stripe still retrying) | left open until Stripe cancels the subscription (state stays `payment_pending`) |
| Latest period, subscription `active`/`trialing` and not cancelling | left open (still `member`): Stripe charges about an hour after the end |
| Otherwise | `closed_at = now`, `end_cause = cancelled` (latest period and subscription cancelled or `cancel_at_period_end`) or `expired`; publishes `MembershipEnded(AccountId, EndedAt = ends_at, Cause)` |

**Stripe decides, the web copies**: there is no retry count or grace period in our code, so changing the retries in the Stripe dashboard needs no change here. Before leaving a period open the job reads the subscription again from Stripe, so a lost cancellation webhook is corrected the same night (if Stripe cannot answer, the local copy stands and a warning is logged).

Closed periods are never revisited, so re-running changes nothing (idempotent). If one account fails the others still run and the job then throws so Hangfire retries. The `ended` e-mail is queued per closed period (key `ended:{periodId}`) before the save; the board summary counts closes from `closed_at`, so nothing else is recorded.

## `membership-reminders` job

Hangfire recurring job `membership-reminders`, 04:30 Europe/Madrid (`MembershipJobs.RemindersCron`, default queue). Entry point `IMembershipJobs.SendRemindersAsync` (`MembershipReminderService`; `MembershipJobsRunner` is the `IMembershipJobs` implementation and delegates to it and to `MembershipExpiryService`). Four independent steps; an item that fails is logged (ids only) and the others continue, then the job throws so Hangfire retries (everything below is idempotent):

| Step | Who | Marker / dedup |
| --- | --- | --- |
| 30-day renewal notice | Open period that covers now and ends within 32 days; `RenewalReminderPlanner.PlanRenewal` decides (due from 30 days before the end, not when a later period exists or the subscription is failing). Variant `auto_charge` (active subscription, no scheduled cancellation) or invitation to renew. | `membership_periods.renewal_reminder_sent_at`; key `renewal-notice:{periodId}` |
| Abandoned checkout | Members with `checkout_session_id` started between 24 h and 16 days ago, not a member now (`PlanAbandonedCheckout`: 24 h, then 7 d; only the 7 d one when late). The Stripe session is re-read: `complete` (webhook not processed yet) or missing means no mail. | `members.checkout_reminder_24h_sent_at` / `_7d_sent_at`; keys `abandoned-24h:{sessionId}`, `abandoned-7d:{sessionId}` |
| 18th-birthday notice | Members with `customer_in_guardian_name = true` whose 18th birthday was within the last 7 days (`AdultPayerNoticeRule`). `GuardianPayerCheck` asks Stripe for the customer e-mail: only when it still equals the guardian e-mail is the notice sent (to the member only); otherwise the flag is cleared. | key `adult-payer:{accountId}` (the e-mail log is the "sent once" record, no extra column) |
| Board summary | Counts of the last 24 hours: joins and renewals (`membership_periods.created_at` by cause), ended (`closed_at` with cause expired/cancelled), payment failures (`subscriptions.last_payment_failed_at`). Counts only, no personal data. Skipped when all are zero, or when `Membership:BoardEmail` is empty (warning logged). | key `board-summary:{yyyy-MM-dd}` (Madrid date) |

## Notifications (M3.9)

`Notifications/MembershipMailer` queues every membership e-mail through `Ams.Messaging.Contracts.IEmailService` with template `membership/{name}` (category `membership`, `AccountId` set, Spanish subject). Membership references only `Ams.Messaging` contracts. Mail is queued BEFORE the markers or the surrounding transaction are saved, and each mail has a deduplication key, so retries are harmless.

**Recipients** (`NotificationRecipientsRule` over `IIdentityApi.GetAgeAsync` + `GetMailInfoAsync`): adults get the mail at their own address; minors at the guardian address stored (encrypted) in `members.guardian_email`, and from 14 on with own access (credentials) also at their own address (one mail with both addresses). No address (e.g. a minor without guardian data) = skipped with a warning (no address in the log). Model keys: `first_name` (the member), `is_minor` (templates switch between "tu cuota" and "la cuota de {first_name}"), `account_url`, `join_url`, `checkout_url`, plus per-mail values. Dates are `d 'de' MMMM 'de' yyyy` (es-ES, Madrid calendar), amounts `10,00 €` (`Domain/MailFormat`).

| Template | Trigger | Dedup key |
| --- | --- | --- |
| `membership/welcome` | `invoice.paid`, cause join | `welcome:{stripeInvoiceId}` |
| `membership/renewal-receipt` | `invoice.paid`, cause renewal | `renewal-receipt:{stripeInvoiceId}` |
| `membership/renewal-notice` | reminders job | `renewal-notice:{periodId}` |
| `membership/payment-failed` | `invoice.payment_failed` (once per invoice) | `payment-failed:{stripeInvoiceId}` |
| `membership/cancellation-scheduled` | `cancel_at_period_end` false to true | `cancellation-scheduled:{stripeEventId}` |
| `membership/reactivated` | `cancel_at_period_end` true to false | `reactivated:{stripeEventId}` |
| `membership/ended` | `membership-expire` closes a period | `ended:{periodId}` |
| `membership/abandoned-checkout` | reminders job (`after_7_days` variant) | `abandoned-24h:{sessionId}` / `abandoned-7d:{sessionId}` |
| `membership/adult-payer-notice` | reminders job | `adult-payer:{accountId}` |
| `membership/board-daily-summary` | reminders job, to `Membership:BoardEmail` | `board-summary:{yyyy-MM-dd}` |

The welcome mail adds an e-mail confirmation link (`IIdentityApi.CreateEmailConfirmationLinkAsync`: fresh token, older unused ones voided, valid 1 h) when the adult's address is still unconfirmed; the sign-up confirmation mail itself is sent at registration as before. Both `welcome` and `renewal-receipt` remind the 14-day withdrawal right and link `{{ base_url }}/legal/condiciones-cuota` (advisor 2026-12-14). Template files, `.txt` twins and `.sample.json` live in `src/Modules/Ams.Messaging/Templates/membership/` (the render-all-templates test covers them).

**Payer name.** `members.customer_in_guardian_name` is set when `CheckoutService` creates the Stripe customer for a minor (migration `AddCustomerInGuardianName` back-fills members that have a customer and guardian data). `GET /api/me/membership` returns `paymentInGuardianName`: the flag is on, the member is now an adult and Stripe (`IStripeGateway.GetCustomerAsync`) says the customer e-mail still equals the guardian e-mail; when it differs the flag is cleared (Stripe is not asked again). A Stripe error answers `false`. The account page then shows "Los pagos siguen a nombre de tu tutor. Puedes cambiar los datos de pago en «Gestionar pago»."

## Dev simulator

`Stripe:Simulator=true` (`Stripe__Simulator`, set in `deploy/docker-compose.dev.yml`) swaps the gateway for one shared in-memory `FakeStripeGateway`. It is refused at startup when `App:Mode=Production` (options validation). The routes below always exist but answer 404 unless the simulator is on.

| Route | What it shows / does |
| --- | --- |
| `GET /api/dev/stripe/checkout/{sessionId}` | Spanish page "Simulador de pago - no es Stripe", 10,00 EUR, buttons "Pagar (tarjeta correcta)", "Pago rechazado", "Cancelar". |
| `POST /api/dev/stripe/checkout/{sessionId}` | `pay`: `CompleteCheckout`, then `checkout.session.completed` + `invoice.paid` go through `StripeWebhookProcessor` in-process (no signature, no HTTP), then 303 to the session's success URL. `decline`: 303 back to the page with an error. `cancel`: 303 to the cancel URL. |
| `GET/POST /api/dev/stripe/portal/{customerId}` | Buttons "Programar baja al final del periodo", "Reactivar", "Simular fallo de renovación", "Simular renovación", link "Volver" (`Stripe:PortalReturnUrl` or `/cuenta?tab=socio`). Each action changes the fake and feeds the matching events (`customer.subscription.updated`, `invoice.payment_failed`, `invoice.paid`) through the processor. |

Forms carry an antiforgery token (hidden field from `IAntiforgery`; the Identity pipeline requires a valid token for signed-in browsers anyway; a POST without it is a 400). Pages are `no-store`, `noindex`, no external assets. The fake is memory only: after an API restart old sessions are gone (404 page), and ids have a random per-run prefix so they cannot collide with rows left in the database.

## Tests

- Unit (`tests/Ams.Membership.Tests/BillingPlannerTests.cs`): period planning, refund status, expiry decisions. `tests/Ams.Stripe.Tests/SimulatorTests.cs`: simulator switch and refusal in Production, fake helpers, concurrency.
- Unit (`MailFormatTests`): Spanish dates and amounts, 18th-birthday window, empty board summary. Integration `NotificationTests`: mails, recipients, variants, dedup keys and idempotent re-runs of the expiry and reminders jobs against a recording `IEmailService` (`RecordingEmailService` in `BillingHost`).
- Integration (`tests/Ams.Api.IntegrationTests/Membership`): `WebhookTests` (signature, join with fiscal data, duplicates, out-of-order, renewal, failed payment, cancel toggle, deleted, refund, unknown account/kind, 500 then successful retry, rollback), `ExpireTests`, `SimulatorTests`. They use `BillingHost`, one `FakeStripeGateway` per host with a random `IdNamespace` (hosts share one database).
