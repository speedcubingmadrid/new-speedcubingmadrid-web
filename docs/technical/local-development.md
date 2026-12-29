# Local development

## Prerequisites

- Docker with Compose v2 (Docker Desktop on Windows/macOS).
- .NET SDK matching `global.json` and Node 24 (only if you run the API or web outside Docker).

## Run the whole stack

```bash
cp .env.example .env    # optional: defaults work for a first run
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.dev.yml up --build
```

This builds the `api` and `web` images from `deploy/docker/*.Dockerfile` and starts Caddy, PostgreSQL and Mailpit.

| URL | What |
| --- | --- |
| https://localhost | Public site through Caddy (`/api`, `/admin`, `/webhooks`, `/health`, `/openapi` go to the API, the rest to the web app) |
| http://localhost:8025 | Mailpit (all outgoing dev mail is captured here) |
| `127.0.0.1:5432` | PostgreSQL (user/db `ams`, password from `.env`, default `change-me`) |

Quick checks (verified 2026-11-17): `/health` and `/health/ready` → `Healthy`; `/api/system/info` → `{"mode":"Staging",…}`; `/` and `/eventos` → 200; `/admin/hangfire` → 401 (closed until the Google admin login, M2.9); `/_internal/*` → 404 from outside.

## Local configuration (set by `docker-compose.dev.yml`)

- `App__Mode=Staging`: locally the API behaves like staging (Stripe test keys only, mail allow-list). `App:Mode` accepts only `Staging` or `Production`; the .NET environment (`ASPNETCORE_ENVIRONMENT=Development`) is a separate setting.
- Mail goes to Mailpit (`Mail__Transport=Smtp`; HTML and text parts, see [messaging.md](messaging.md)), but the staging allow-list only lets through test domains: **register test accounts with `@example.com`, `@example.org` or `@test.local` addresses** or the mail is dropped (and logged).
- `Contact__To=contacto@example.org`: the board copy of `/contacto` messages lands in Mailpit too.
- `Altcha__HmacKey` has a fixed dev-only value so challenges survive API restarts.
- The competitions list on `/eventos` is empty until the nightly `sync-competitions` job runs (01:15 Europe/Madrid). There is no manual trigger yet (the Hangfire dashboard opens with the admin login, M2.9).

## Reset local data

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.dev.yml down -v   # -v deletes the DB, keys and Caddy volumes
```

The Data Protection key ring lives on the `ams_keys` volume; deleting it makes previously encrypted local data unreadable (fine for throw-away dev data).

## HTTPS and the Caddy internal CA

For `localhost` Caddy issues certificates from its own internal CA, so the browser warns until you trust it. Either accept the warning, or install the root certificate:

```bash
docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.dev.yml cp caddy:/data/caddy/pki/authorities/local/root.crt ./caddy-root.crt
```

Then import `caddy-root.crt` into your OS/browser trust store. Cookies use the `__Host-` prefix, which requires HTTPS, so always use https://localhost.

## WCA simulator (no WCA credentials needed)

`docker-compose.dev.yml` sets `Wca__OAuth__Simulator=true`: "Entrar con la WCA" (on `/acceder`, `/registro`, `/hazte-socio`) and "Vincular mi cuenta de la WCA" (Mi cuenta > Acceso) open a local page "Simulador — no es la WCA" (`/api/dev/wca/authorize`) where you type the WCA user number, WCA ID (empty = never competed), name and country, then **Autorizar**. Use a new user number for a new WCA person; the same number signs in the account already linked to it. The nightly WCA ID check calls the real WCA API (`users/{id}`), so fake user numbers just stay without WCA ID locally. Details: [wca-account](wca-account.md#dev-simulator).

**Real WCA locally** (optional): put `Wca__OAuth__ClientId` / `Wca__OAuth__ClientSecret` in the repo-root `.env` (`https://localhost/api/auth/wca/callback` must be a redirect URI of the WCA application) and recreate the api with the extra override `-f deploy/docker-compose.wca-real.yml`, which turns the simulator off. Mails to your real address are dropped by the local allow-list (`Mail__AllowList`); the sign-in itself does not need them. Recreate the api without the override to go back to the simulator.

## Stripe simulator (no Stripe account needed)

`docker-compose.dev.yml` sets `Stripe__Simulator=true`: the API uses an in-memory fake Stripe and serves fake Checkout and Customer Portal pages under `/api/dev/stripe`. To walk the join flow:

1. Open https://localhost/hazte-socio, register or sign in (use an `@example.org` address) and press "Pagar con tarjeta".
2. You land on the page "Simulador de pago - no es Stripe": "Pagar (tarjeta correcta)" completes the payment and runs the webhook handlers in-process, then redirects to `/hazte-socio/gracias`; "Pago rechazado" shows the page again with an error; "Cancelar" goes back to `/hazte-socio?step=pago`.
3. In "Mi cuenta -> Socio", "Gestionar pago" opens the portal simulator: schedule or undo the cancellation, simulate a failed renewal (account becomes "pago pendiente") or a renewal (adds the next period).

The simulator state lives in API memory: restarting the API loses the fake Stripe sessions and subscriptions (database rows stay; ids carry a random per-run prefix so they never collide). It is refused at startup when `App__Mode=Production`. Details: [membership-billing](membership-billing.md#dev-simulator).

## Stripe CLI (optional)

The `stripe-cli` service forwards test webhooks to the API. It is under the `tools` profile and needs a **test** key:

```bash
STRIPE_API_KEY=sk_test_xxx docker compose -f deploy/docker-compose.yml -f deploy/docker-compose.dev.yml --profile tools up stripe-cli
```

Copy the signing secret it prints into `Stripe__WebhookSecret` in `.env`.

## Notes

- The images are built with the repository root as build context.
- Status: infrastructure files are defaults pending review, see [infrastructure.md](infrastructure.md).
