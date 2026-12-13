# Stripe integration (`Ams.Stripe`)

Library `src/Integrations/Ams.Stripe`: the only place that knows `Stripe.net`. It exposes our own DTO records, so no Stripe type leaks into the modules. It has no database, jobs or endpoints: Membership consumes it (webhooks and jobs: [membership-billing](membership-billing.md)). Status: **checked against the real test mode on 2026-12-11** ([results](#test-clock-results)); normal tests run against the fake.

Related: [membership](membership.md) (periods, states, reminders) · [data-model](data-model.md#membership-schema) · [configuration](configuration.md#stripe) · [wca-integration](wca-integration.md) (same integration pattern)

## Packages and pinned API version (Q-006)

| Item | Value |
| --- | --- |
| NuGet package | `Stripe.net` **53.1.0** (published 2026-10-29; 53.2.0 was only a day old and 53.x pre-releases are not used) |
| Stripe API version | **`2026-10-28.endive`** |

`Stripe.net` sends its own API version as `Stripe-Version` on every request and the property is read-only, so **the package version is the pin**: upgrading the package moves the API version. `StripeApiVersion.Expected` records the version the mapping was written for and a unit test (`StripeApiVersionTests`) fails when `StripeApiVersion.Pinned` (the SDK value) differs. If it fails after an upgrade: re-check `StripeMapping` against the new version, update `Expected` and this page, and set the webhook endpoint to the same API version in the dashboard.

Mapping consequences of the pinned version (basil and later):

- `current_period_start/end` are read from the **subscription items**, not the subscription (`StripeSubscription.CurrentPeriodEnd` = latest end among items).
- `invoice.payment_intent` no longer exists: the payment intent that paid an invoice comes from the expanded `invoice.payments`, and the charge from `payment_intent.latest_charge` (`GetInvoiceAsync` does the extra call).
- The invoice subscription id comes from `invoice.parent.subscription_details`; tax from `invoice.total_taxes`; the service period from the first invoice line (`StripeInvoice.PeriodStart/End`), which is what the spec calls "the invoice period".
- Checkout rejects `payment_method_types` (removed in `2026-09-30.endive`): card only is `AllowedPaymentMethodTypes = ["card"]`. Without it the dashboard defaults apply (card and Klarna).
- New subscriptions use **flexible billing**: the Customer Portal schedules a cancellation as a `cancel_at` date and leaves `cancel_at_period_end` false. `StripeSubscription.CancelAtPeriodEnd` is true for either; `cancel_at_period_end=false` undoes both (sending the two parameters together is an error).

Fixtures with this shape are in `tests/Ams.Stripe.Tests/Fixtures` (`subscription.json`, `invoice.json`), sanitised test-mode responses of 2026-12-11, exercised by `StripeMappingTests`.

## Public surface

| Type | Purpose |
| --- | --- |
| `IStripeGateway` | `CreateCustomerAsync`, `CreateSubscriptionCheckoutAsync`, `GetCheckoutSessionAsync`, `GetSubscriptionAsync`, `GetInvoiceAsync`, `GetChargeAsync`, `GetBalanceTransactionAsync`, `CreatePortalSessionAsync`, `CancelSubscriptionAsync(AtPeriodEnd or Immediately)`, `ResumeSubscriptionAsync` (undoes a scheduled cancellation: `cancel_at_period_end=false`; used by the member self-service reactivate), `ConstructWebhookEvent(payload, signatureHeader)` |
| DTOs | `CreateCheckoutSessionRequest`, `CreateCustomerRequest`, `StripeCheckoutSession`, `StripeSubscription`, `StripeInvoice`, `StripeCharge`, `StripeBalanceTransaction`, `StripeBillingPortalSession`, `StripeWebhookEvent` (money in euro cents) |
| Exceptions | `StripeNotConfiguredException` (no key or no webhook secret), `StripeSignatureException` (bad webhook signature, answer 400), `StripeGatewayException` (Stripe rejected or unreachable; message has status and code, never keys or bodies) |
| `AddStripeGateway(services, configuration)` | options + real gateway; called by `AddMembershipModule` |
| `Ams.Stripe.Testing.FakeStripeGateway` | in-memory double, see below |
| `StripeKeyGuard`, `StripeApiVersion`, `StripeOptions` | key/mode check, version pin, configuration |

Retrieval methods return `null` on a Stripe 404 and throw `StripeGatewayException` on anything else. The SDK retries network errors and 409/429/5xx (`Stripe:MaxNetworkRetries`, default 2); creation calls accept an `IdempotencyKey`. The real gateway builds one `StripeClient` on first use, so a missing key only fails when Stripe is actually called.

### Checkout request

`CreateSubscriptionCheckoutAsync` resolves the price from `lookup_key` (`Stripe:PriceLookupKey` or the request override, active prices only), then creates a session with `mode=subscription`, `locale=es`, card only, no promotion codes, one line item, `client_reference_id` and `metadata` (and `subscription_data.metadata`) from the request, the given success and cancel URLs, optional `subscription_data.trial_end` (invitation to renew a manual membership, charge on the end date), the existing customer (or the e-mail when there is none) and `expires_at` = 24 h minus one minute (Stripe's limit is 24 h from creation).

### Webhook verification

`ConstructWebhookEvent` checks `Stripe-Signature` with `EventUtility.ValidateSignature` (HMAC-SHA256 over `t.payload`, tolerance `Stripe:WebhookToleranceSeconds`, default 300 s) and then extracts `id`, `type`, `created`, `livemode`, `api_version`, `data.object.object/id/metadata` from the raw JSON. It does **not** deserialize into Stripe types and does not reject events rendered with another API version: handlers must re-read the subscription or invoice from Stripe (spec), so the embedded object is never trusted. The raw payload is returned to be stored in `stripe_events`.

## `FakeStripeGateway`

Deterministic and in memory; ids are sequential (`cs_test_1`, `sub_test_2`, ...), time comes from the injected `TimeProvider`. Scripting helpers for tests:

- `CompleteCheckout(sessionId)`: the session becomes `complete`; a customer, an `active` subscription (12 months from now) and a paid first invoice, charge and balance transaction (10.00 gross, 0.25 fee, 9.75 net) appear.
- `Renew(subscriptionId)`, `FailPayment(subscriptionId)` (`past_due`), `ExpireCheckout(sessionId)`, `SetSubscription`, `SetInvoice`, `SetCharge`.
- `SignWebhook(payload)` and `BuildEvent(...)` produce a payload and a valid `Stripe-Signature` with `WebhookSecret` (default `whsec_fake_secret`), using the real signing algorithm.
- `CheckoutBaseUrl` / `PortalBaseUrl` (URLs of the dev simulator pages), `IdNamespace` (random id infix so ids of different runs or hosts sharing a database never collide), `Reactivate`, `FailPayment` (returns the open invoice), `Refund`, `SubscriptionOf`, `CheckoutRequestOf`, `BuildWebhookEvent` (unsigned event for in-process delivery). Mutating helpers run under one lock: the fake is safe as a shared singleton.
- `ResumeSubscriptionAsync` clears `CancelAtPeriodEnd`/`CancelAt` (404-style `StripeGatewayException` for an unknown subscription); `Reactivate` is the same change as a scripting helper.
- `FailWith` makes every call throw; `Calls` and `CheckoutRequests` record what was called.

Integration tests replace `IStripeGateway` with an instance of it; no test ever reaches Stripe.

### Simulator mode

`Stripe:Simulator=true` (`Stripe__Simulator`) registers one shared `FakeStripeGateway` as `IStripeGateway` whose checkout and portal URLs point to `{App:PublicBaseUrl}/api/dev/stripe/...`. Options validation (`ValidateOnStart`) refuses it when `App:Mode=Production`. Only `deploy/docker-compose.dev.yml` enables it. See [membership-billing](membership-billing.md#dev-simulator) and [local-development](local-development.md#stripe-simulator-no-stripe-account-needed).

## Safety guards

- `StripeKeyGuard`: a key containing `_live_` is refused unless `App:Mode=Production`. It runs as options validation with `ValidateOnStart` (startup aborts with a clear message). The host's `ModeGuard` additionally refuses test keys in Production and checks the publishable key.
- A missing `Stripe:SecretKey` is **not** an error at startup (U-04 pending, and the app has other features); any gateway call then throws `StripeNotConfiguredException`.
- Logging: personal fields of the DTOs (`CustomerEmail`, `CustomerName`, `BillingName`) are `[Sensitive]`. Never log webhook payloads or keys.

## Stripe dashboard steps (user side, M3.1)

Not done by code. Done in **test mode** on 2026-12-10/11 (except the e-mails, which cannot be edited there); repeat them in live mode before the cutover:

1. Product "Cuota socio AMS" with a yearly price of 10 EUR and `lookup_key = membership_yearly`.
2. Customer Portal: update card, view and download invoices, cancel **at period end** only, no plan switching, no pause. Disable Stripe's customer e-mails (the web sends them).
3. Webhook endpoint `https://<host>/webhooks/stripe` (implemented in M3.5, see [membership-billing](membership-billing.md)) with API version `2026-10-28.endive` and events `checkout.session.completed`, `checkout.session.expired`, `invoice.paid`, `invoice.payment_failed`, `customer.subscription.updated`, `customer.subscription.deleted`, `charge.refunded`; copy the signing secret to `Stripe__WebhookSecret`.
4. Locally: `stripe listen --forward-to localhost:<port>/webhooks/stripe` prints a `whsec_` secret for development.

## Test clock results

Harness: `tests/Ams.Api.IntegrationTests/StripeLive` (`Category=StripeLive`). It uses the real gateway, real test clocks and the real event bodies: read from `/v1/events`, signed with a local secret and posted to `/webhooks/stripe`, so no Stripe CLI or public URL is needed. Every test deletes its clock, which deletes its customer and subscription. Tests are **skipped unless `STRIPE_TEST_SECRET_KEY` is a test key**, so CI never reaches Stripe. The key lives in the git-ignored `.env`:

```bash
export STRIPE_TEST_SECRET_KEY="$(sed -n 's/^STRIPE_TEST_SECRET_KEY=//p' .env | tr -d '')"
dotnet test tests/Ams.Api.IntegrationTests --filter Category=StripeLive   # about 4 minutes, needs Docker
```

Use the filter: these tests move their host clock a year ahead on the shared test database. `STRIPE_FIXTURES_DIR` makes one of them save raw responses to refresh the fixtures (sanitise before committing). The staging webhook also receives these events and answers `unknown_account` (harmless).

Run of 2026-12-11, all passed:

| Case | Result |
| --- | --- |
| Join | Payment of 10.00 EUR with charge, balance transaction and fee (0.57 with Stripe's generic test card, not the real cost); 12-month period; welcome mail |
| Renewal (+1 year) | Second payment; the new year starts where the first ends |
| Duplicate and out-of-order events | Replayed events answer `duplicate`; nothing changes |
| Failed renewal (card 0341), then new card | `past_due` and one "payment failed" mail; paying recovers it and adds the year |
| Failed renewal, never paid | 5 attempts, **cancelled after 3 weeks** (the dashboard default, kept by board decision); member all that time, then closed |
| Cancel at period end | Keeps the year, then `canceled`; no second charge |
| Cancel by date (as the portal does), undo, cancel again | Seen as scheduled, undone and ended. **Failed before the fix** of `cancel_at` |
| Reactivation | Renews normally |
| Refund | Recorded; membership kept |
| Our Checkout and portal sessions | Accepted, card only. **Checkout was rejected before the fix** of `payment_method_types` |

Not covered by the harness: the hosted payment page with cards 4242, decline and 3DS, and the portal buttons. By hand on staging, pending.

## Tests

`tests/Ams.Stripe.Tests`: key guard and options validation, API version pin, mapping from fixtures (period from items, invoice payment intent and line period), webhook signature (tampered body, wrong secret, missing or malformed header, stale timestamp), fake behaviour. Mode check unit tests for the host `ModeGuard` stay in `Ams.Api.IntegrationTests`.
