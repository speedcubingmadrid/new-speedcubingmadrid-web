# Contact form (M1.9)

`POST /api/contact` lives in the Messaging module (`Ams.Messaging/Endpoints/ContactEndpoints.cs`). User view: [contact](../functional/contact.md).

Related: [configuration](configuration.md#contact-form) · [identity](identity.md) (ALTCHA, rate limiting, CSRF)

## Request

Anonymous. JSON body (camelCase):

| Field | Rule | Error code |
| --- | --- | --- |
| `name` | required, at most 100 characters; control characters (line breaks) become spaces | `name_required`, `name_too_long` |
| `email` | required, valid shape, at most 254 characters | `email_required`, `email_invalid` |
| `subject` | one of `General`, `Socios`, `Liga`, `Competiciones`, `Otro` | `subject_invalid` |
| `message` | 10 to 5000 characters after trimming | `message_too_short`, `message_too_long` |
| `acceptPolicy` | must be `true` | `accept_policy_required` |
| `altcha` | valid, unused ALTCHA solution | `altcha_invalid` |

Responses: 202 `{ "status": "sent" }`; 400 `ValidationProblem` (codes per field); 429 `{ code: "rate_limited" }` with `Retry-After`.

The ALTCHA solution is verified **after** the other fields, so a typo does not consume the one-use solution. ALTCHA comes from `Ams.SharedKernel.Security.IAltchaService` (registered by the Identity module's `AddAltcha`). Messaging does not reference Identity: Identity references Messaging for mail, so the reverse would be a cycle.

CSRF: the Identity pipeline only checks the antiforgery header for cookie-authenticated users, exactly as for `/api/auth/register`. An anonymous caller sends none; a signed-in caller must send `X-CSRF-TOKEN` like on any other mutation.

## Rate limit

Policy `contact`: fixed window of 1 hour per client IP with `Contact:RateLimitPerHour` permits (default 5). The policy is registered by the Messaging module; the limiter middleware is added by the Identity pipeline (`UseRateLimiter`) and shares its 429 body.

## Mail

Two messages queued with `IEmailService` (templates `contact/board` and `contact/copy`, Spanish text; see [messaging.md](messaging.md)):

1. To `Contact:To` (default `notificaciones-web@speedcubingmadrid.org`), subject `[Contacto web] <subject>`, `Reply-To` = sender, body with name, e-mail, subject and message.
2. A copy to the sender with a short acknowledgement and the message, no `Reply-To`.

`EmailMessage` has an optional `ReplyTo` (added as the last parameter, backward compatible). The File transport writes a `Reply-To:` line and the SMTP transport sets `ReplyToList`. In Staging the allow-list transport drops recipients that are not allowed, as for every mail. The future Gmail transport must honour `ReplyTo` too.

## What is stored

No contact table and no audit row. The mail queue (`messaging.email_log`) holds the board mail and the copy **encrypted** while they wait to be sent, and empties subject, body and Reply-To as soon as they are delivered (a failed mail keeps them until handled). The message text, name and e-mail are never logged (request logging records only method, path and status).

## Tests

`ContactEndpointsTests` (integration): valid send, Reply-To and copy, header-injection cleanup, validation codes, length limits, ALTCHA missing/garbage/reused, rate limit, nothing stored. `EmailTransportTests`: `Reply-To` in the file transport.
