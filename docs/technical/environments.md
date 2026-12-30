# Environments

There is a single server until cutover: the future production instance runs in **staging mode** at `new.speedcubingmadrid.org`. A separate staging instance is created afterwards.

| Mode | `App__Mode` / `MODE` | Purpose |
| --- | --- | --- |
| development | `development` | Local machine, Mailpit, Stripe test keys |
| staging | `staging` | The server before cutover: Stripe **test** keys, fake data only |
| production | `production` | Real keys and real data |

## Staging behaviours

- Visible "staging" banner on the site.
- Not indexed: `noindex` meta tag, `X-Robots-Tag: noindex, nofollow` (Caddy, when `MODE=staging`) and a disallowing `robots.txt`.
- Stripe: the API refuses to start or process payments if live keys are used in staging (and test keys in production).
- Mail: only addresses in `Mail__AllowList` receive email.
- Members' Google Group: the group follows `App__Mode`, so staging syncs only the test group `socios-dev@` (with `Google__SyncGroups=true`). The real group `notificaciones-socios@` is used, and allowed, only with `App__Mode=production`.

(The banner, guard and allow-list are implemented by the API/web code, not by the infrastructure files.)

## Cutover checklist (staging to production)

1. Backup of the staging server; confirm a restore works.
2. Empty the database (staging data is fake) and re-run migrations.
3. Replace Stripe keys and webhook secret with live ones; update the Stripe webhook endpoint.
4. Set `App__Mode=production`, `MODE=production`, `PUBLIC_MODE=production`, `Google__SyncGroups=true` (the members' group switches to `notificaciones-socios@` with the mode), clear `Mail__AllowList`.
5. DNS: point `@` and `www` to the server IP (manual, in Google DNS); set `SITE_ADDRESS` accordingly and check the certificate.
6. WCA sign-in: nothing to change if the production redirect URIs were registered once ([wca-account](wca-account.md#setup-once)); after the switch `curl -s https://speedcubingmadrid.org/api/auth/wca` must answer `{"enabled":true}` and "Entrar con la WCA" must come back signed in.
7. Verify robots/noindex are gone, banner hidden, health checks green.
8. Create the separate staging instance if still wanted.
