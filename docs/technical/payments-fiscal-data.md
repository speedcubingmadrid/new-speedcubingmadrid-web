# Payments: fiscal data capture

What the web stores about every membership payment (M3.11), where each value comes from at Stripe, how it is rounded, and what is still open for the association's advisor. Table: `membership.payments`. Code: `Billing/PaymentBuilder.cs` (pure mapping), `Billing/StripeWebhookProcessor.cs` (writes the row on `invoice.paid`, updates refunds on `charge.refunded`), `Ams.Stripe/StripeMapping.cs`. The webhook flow is in [membership-billing.md](membership-billing.md), the gateway in [stripe.md](stripe.md).

Stripe API version is pinned to `2026-10-28.endive` (`StripeApiVersion.Pinned`). Objects are always **re-read** from Stripe by id (the webhook body is never trusted): invoice (`payments` expanded), its payment intent, the charge and the balance transaction.

## Columns

Money columns are `numeric(12,2)` in euros. Stripe reports **minor units** (cents, `long`); the conversion is `cents / 100m` (exact decimal division, no floating point; cents map to exactly 2 decimals, so nothing is rounded).

| Column | Stripe source (object.field) | Notes |
| --- | --- | --- |
| `id` | - | uuid v7, ours. |
| `account_id` | subscription `metadata.account_id` | The member the payment is for. |
| `paid_by_account_id` | - | Reserved for the guardian account that paid; not filled yet. |
| `kind` | - | `membership` (the only kind built; `donation` reserved). |
| `source` | - | `stripe` or `manual`. |
| `method` | - | Manual only: `cash`, `transfer`, `bizum`, ... |
| `stripe_invoice_id` | invoice.`id` | Unique. Idempotency key of the payment. |
| `stripe_charge_id` | charge.`id` (invoice payment -> payment intent `latest_charge`) | Unique. Key used by `charge.refunded`. |
| `stripe_payment_intent_id` | charge.`payment_intent`, else invoice `payments[paid].payment.payment_intent` | |
| `stripe_balance_transaction_id` | charge.`balance_transaction` | Null if the charge has none. |
| `receipt_number` | charge.`receipt_number`, else invoice.`number` | Stripe only sets `charge.receipt_number` once a receipt e-mail went out, so the invoice number is the usual value. Cut at 100 chars. |
| `receipt_url` | charge.`receipt_url`, else invoice.`hosted_invoice_url` | Longer than 500 chars: stored as null (never truncated, a cut link is broken). |
| `amount_gross` | charge.`amount`, else invoice.`amount_paid` | What the payer was charged, taxes included. |
| `stripe_fee` | balance_transaction.`fee` | Processing fee. 0 when there is no balance transaction. |
| `amount_net` | balance_transaction.`net` (amount minus fee, as Stripe computes it), else `gross - fee` | Taken from Stripe, not recomputed, so it matches the payout reports. |
| `currency` | charge.`currency`, else invoice.`currency` | Lower-case ISO. Always `eur` in practice. |
| `tax_amount` | sum of invoice `total_taxes[].amount` | 0 when Stripe Tax is off (the current setup). |
| `tax_rate` | derived: `round(tax / (gross - tax) * 100, 2)` | Null when `tax_amount` is 0 (Stripe Tax off): "unknown / not applicable", not "0 %". Assumes a tax-inclusive price. |
| `refunded_amount` | charge.`amount_refunded` | Cumulative, capped at `amount_gross` (check constraint). Updated by `charge.refunded`. |
| `refunded_at` | - | When `charge.refunded` last raised `refunded_amount` (or the processing time when the charge was already refunded on `invoice.paid`). Null when never refunded. The migration filled it with `updated_at` for older refunds. The VAT report counts a refund in the period of this date. |
| `payer_name` | charge.`billing_details.name`, else invoice.`customer_name` | Personal data. Cut at 200 chars. For a minor's membership paid by a guardian it is the guardian's name. |
| `payer_nif` | invoice.`customer_tax_ids[]`, type `es_cif` first, then `eu_vat` | **Encrypted** (purpose `Ams.Membership.payments.payer_nif`). Trimmed and upper-cased. Null unless the customer has a tax id at Stripe (Checkout does not ask for it today, see open questions). |
| `paid_at` | invoice.`status_transitions.paid_at`, else charge.`created`, else processing time | UTC `timestamptz`; the Madrid calendar date is what a ledger shows. |
| `status` | derived | `paid`, `partially_refunded`, `refunded` (`failed` reserved). |
| `recorded_by_account_id` | - | Manual payments: the board member who typed it. |
| `created_at`, `updated_at` | - | Row timestamps. |

The NIF is read from the invoice (`customer_tax_ids`), so no extra gateway call exists: `StripeInvoice.CustomerTaxIds` carries it and the fake supports it through `SetInvoice`.

## Refunds

- `charge.refunded` re-reads the charge and sets `refunded_amount = charge.amount_refunded / 100` and the status (`partially_refunded` below gross, `refunded` at gross). Several partial refunds accumulate because Stripe reports the cumulative figure. The event can be replayed safely.
- **Stripe does not return its processing fee on refunds** (the fee stays charged, and there is no fee for the refund itself). So `stripe_fee` and `amount_net` keep the values of the original charge. Money actually kept after refunds is `amount_net - refunded_amount`; the fiscal base after refunds is `amount_gross - refunded_amount`. No refund-fee column exists.
- A refund that arrives **before** the invoice was processed is ignored (`payment_not_found`); nothing is lost because the payment is built from the charge as it is at that moment, including `amount_refunded`.
- A refund does not end the membership (board decision, D-033). Disputes/chargebacks (`charge.dispute.*`) are not handled yet.

## Currency

Charges are EUR and the Stripe account settles in EUR. If a balance transaction ever comes in another currency (settlement conversion), the row is stored **as Stripe reports it**: `amount_gross` and `currency` are the charge's, `stripe_fee` and `amount_net` are the balance transaction's (in its currency), and a warning is logged ("the balance transaction is in another currency than the charge"). The exchange rate is not stored; such a row needs a manual review, and columns would be added if it ever happens.

## Tax

Stripe Tax is off, so Stripe reports no taxes: `tax_amount = 0`, `tax_rate = null`. If taxes are enabled, `tax_amount` is the sum of the invoice's total taxes and `tax_rate` is derived as above. Whether the membership fee carries VAT at all is an advisor question.

## Manual payments

Recorded by the board (`MemberCommands`, manual membership): `source = manual`, `method`, `amount_gross = amount_net = amount`, `stripe_fee = 0`, no Stripe ids, no receipt, `paid_at` = the paid-on day at 00:00 Madrid, `recorded_by_account_id` = the actor. Tax, payer name and NIF are empty (the member is the payer).

## What the treasurer can export today

- The member file in the admin panel lists each member's payments (date, amounts, receipt, status).
- The member export (xlsx/CSV) is about members, not payments.
- The **VAT report** (phase 1, panel "Informe de IVA") lists every payment and refund of a year or quarter with base, VAT, Stripe fee and net, totals per quarter, and downloads as xlsx/CSV (payer NIF only with a reason). See [membership-admin.md](membership-admin.md#vat-report).

## Open questions for the advisor

1. **Receipt numbering.** `receipt_number` is Stripe's invoice number (per Stripe account), not a sequence the association controls. Is that acceptable as the association's receipt number, or does it need its own correlative series (also covering manual payments, which have no number today)?
2. **Receipt or invoice?** Stripe-generated receipts/invoices are not Spanish *facturas*. Do membership fees need a legal receipt, an invoice, or neither?
3. **Payer NIF.** Stripe Checkout does not ask for a tax id (`tax_id_collection` off), so `payer_nif` stays empty. Is the NIF needed per payment (e.g. donation certificates, annual reporting) or only per member (already on the member file)? If per payment, enable tax id collection or copy it from the member.
4. **VAT.** Confirm the fee is outside VAT; then `tax_rate` stays null. Otherwise Stripe Tax or a fixed rate has to be configured.
5. **Refund accounting.** Confirm the treatment of the unrefunded Stripe fee on a refund (expense of the association) and whether each refund must be dated (only the cumulative amount and the date of the last refund are stored: two partial refunds in different quarters both count in the quarter of the last one).
6. **Retention.** How long must payment rows (name, NIF) be kept, and is anonymising afterwards required? (Interacts with the data-erasure flow.)
