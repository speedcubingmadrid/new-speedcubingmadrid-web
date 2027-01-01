# CI/CD

## CI (`.github/workflows/ci.yml`)

Runs on pull requests and pushes to `main`. Every action is pinned to a full commit SHA, with the exact release tag in the trailing comment (all pinned 2026-11-30; resolved with `git ls-remote`, or `.github/scripts/pin-actions.sh` when `gh` is available). Dependabot (`github-actions` ecosystem) keeps the SHAs current. The `workflow-hygiene` job fails on an unpinned action once the repository variable `FAIL_ON_UNPINNED=1` is set ([github-settings](github-settings.md)).

| Job | What | Notes |
| --- | --- | --- |
| `dotnet` | `setup-dotnet` (version from `global.json`), restore, build, test on `Ams.slnx` | Testcontainers works on `ubuntu-latest` |
| `web` | Node 24, `npm ci`, lint, typecheck, test, build in `web/`, then starts the built server and runs `scripts/verify-csp.ts` | Skipped when `web/package.json` does not exist; the CSP step fails if an inline script or style is not covered by the page's own CSP |
| `panel` | Same steps in `panel/` (admin SPA, see [admin panel](admin-panel.md)), plus `npm run check:api`: fails when `src/api/schema.gen.ts` is stale against `panel/openapi/v1.json` (the snapshot itself is guarded by the `dotnet` job's `OpenApiSnapshotTests`) | Skipped when `panel/package.json` does not exist |
| `terraform` | `terraform fmt -check`, `init -backend=false`, `validate` | Only when files under `infra/` changed |

## E2E workflow (`.github/workflows/e2e.yml`)

A separate workflow, not a job of `ci.yml`: it builds the whole compose stack (several minutes), has its own triggers (nightly schedule, manual dispatch) and its own concurrency group, and `ci.yml` stays fast. One job `e2e` on `ubuntu-latest`:

| Trigger | Suite |
| --- | --- |
| `pull_request` | smoke subset (`npm run test:smoke`, tests tagged `@smoke`) |
| `schedule` (03:30 UTC nightly) | full suite (`npm test`, about 10 minutes because of the server rate limits) |
| `workflow_dispatch` | input `suite`: `full` (default) or `smoke` |

Steps: generate a throw-away `.env` (random `POSTGRES_PASSWORD` and `CACHE_PURGE_SECRET`, no real secrets; compose also works without it) -> `docker compose --env-file .env -f deploy/docker-compose.yml -f deploy/docker-compose.dev.yml up --build -d --wait` (dev mode: Stripe simulator, dev admin login, mail to Mailpit) -> wait for `https://localhost/health/ready` and Mailpit -> `npm ci` and `npx playwright install --with-deps chromium` in `e2e/` -> run the suite with `CI=1` (one retry) and `E2E_BROWSER=chromium` -> on failure upload `e2e/playwright-report` and `e2e/test-results` (traces, screenshots) as the artifact `playwright-report` (7 days) and print the last 200 container log lines -> always `down -v`. HTTPS: Caddy uses its internal CA and the suite runs with `ignoreHTTPSErrors` (already in `playwright.config.ts`), so the CA is not installed on the runner. Actions are pinned to commit SHAs like in `ci.yml`. Not run remotely yet; the YAML was only parsed locally (no `actionlint` available). INFRA-REVIEW (IR-07): runner cost, whether the PR smoke run becomes a required check, schedule hour.

## Security workflows

| Workflow / job | What | Gate |
| --- | --- | --- |
| `codeql.yml` | CodeQL `security-extended` for C# and JavaScript/TypeScript (no build needed); PRs, `main`, weekly | Results in the Security tab (needs code scanning enabled). Skipped while the repository is private: code scanning on private repos needs GitHub Advanced Security |
| `security.yml` `nuget-vulnerabilities` | `dotnet list package --vulnerable --include-transitive` (JSON output) | Fails on High or Critical |
| `security.yml` `npm-audit` | `npm audit --omit=dev --audit-level=high` in `web/` and `panel/` | Fails on High and above |
| `security.yml` `trivy-fs` | Trivy on the repository: vulnerabilities, secrets, misconfiguration (Dockerfiles, compose, Terraform, workflows) | Fails on High/Critical with a fix available |
| `security.yml` `trivy-images` | Builds the api, web and caddy images as the deploy will and scans them | Same |
| `security.yml` `workflow-hygiene` | Reports unpinned actions (warning until the repository variable `FAIL_ON_UNPINNED=1`), fails if `security.txt` expires within 30 days, validates the Caddyfile with `caddy validate` | See left |
| `zap-baseline.yml` | OWASP ZAP baseline (passive scan) against a given HTTPS target; manual or `workflow_call` from the future staging deploy | Fails on High alerts; the target host must be in the repository variable `ZAP_ALLOWED_HOSTS` |
| `.github/dependabot.yml` | Weekly updates for nuget, npm (`web`, `panel`, `e2e`), github-actions and docker; a `cooldown` of 14 days so only releases at least two weeks old are proposed | Minor and patch updates are grouped |

Accepted Trivy findings live in `.trivyignore.yaml` (repository root), used by both Trivy jobs. Each entry is scoped to the file or binary it applies to, states the reason, and points to an `INFRA-REVIEW` row or carries an `expired_at` date so it comes back. Current entries: only Caddy running as root (IR-14); no vulnerability is accepted. The Caddy binary is **built from source** in `deploy/docker/caddy.Dockerfile` (stage `caddy`: `xcaddy` v0.4.7 on `golang:1.27.5-alpine` builds Caddy v2.11.9 with `golang.org/x/net` v0.64.0 and `klauspost/compress` v1.20.2 replaced) and copied over the one of the official `caddy:2` image, with the same `cap_net_bind_service` capability: the upstream binary (go1.27.3) carried seven Go, `x/net` and `compress` advisories that were accepted until 2027-01-15 (removed 2027-01-01). Drop the stage once `docker run --rm caddy:2 caddy build-info` shows Go >= 1.27.5 and those module versions or newer; when bumping Caddy, bump the `xcaddy build` version too (the official image and the copied binary must match). The web image applies Debian security updates at build time (`apt-get upgrade`, so fixed OS advisories do not wait for a new `node:24-slim`) and removes npm/npx/corepack and yarn, which the runtime does not use. The API image (Ubuntu-based `aspnet:10.0`) also runs `apt-get upgrade`, and the Caddy image does the same with `apk upgrade --no-cache` (Alpine fixes in busybox/OpenSSL published after the upstream `caddy:2` build). Local run: `docker run --rm -v "$PWD:/repo:ro" -w /repo aquasec/trivy:0.70.0 fs --scanners vuln,secret,misconfig --severity HIGH,CRITICAL --ignore-unfixed --ignorefile .trivyignore.yaml .`

Transitive packages that a direct dependency does not yet pull at a fixed version are pinned through `overrides` in the `package.json` (exact version, also at least two weeks old). Current entries: `cross-spawn` `7.1.1` in `web`, `panel` and `e2e` (Windows command and argument injection advisories; `eslint` still allows 7.0.x); `minimatch` `11.0.12` in `web`, `panel` and `e2e` (cache-key advisory, low); in `web` only, for the `astro` → `svgo` build-time chain, `css-select` `7.0.0`, `css-what` `8.1.0` and `domutils` `4.1.2` (parser stack overflow, CSS injection and quadratic-time advisories; `svgo` 4.1.0 still asks for `css-select` 6 and `css-what` 7, checked to optimise SVGs with inline styles correctly). Remove an override once the direct dependency requires the fixed version.

`security.yml` and `codeql.yml` also run weekly, because new advisories appear without code changes. Local equivalent of the .NET check: `dotnet list Ams.slnx package --vulnerable --include-transitive`.

Repository settings that no workflow can set (branch protection, signed commits, secret scanning, code scanning, private vulnerability reporting) are listed in [security](security.md#user-side-steps).

## Terraform (`terraform.yml`)

Manual workflow (D4, D-064): **Actions → terraform → Run workflow**, branch `main`. Terraform 1.17.2; AWS provider pinned to 6.73.0 with checksums in `infra/terraform/.terraform.lock.hcl` (`init -lockfile=readonly`, here and in the CI `terraform` job).

```mermaid
flowchart LR
  run[Run workflow<br>apply ticked or not] --> a1{Approve<br>infra}
  a1 --> plan[plan: check bundle and blueprint,<br>plan to job summary, hash of changes]
  plan -->|apply ticked and changes| a2{Approve<br>infra again}
  a2 --> apply[apply: plan again,<br>same hash? apply, outputs]
```

- Both jobs use the environment `infra` (`main` only, required reviewer). The AWS role `ams-github-terraform` trusts only that environment (OIDC, [aws-setup](aws-setup.md)).
- `plan` fails early when the Lightsail bundle or blueprint is not available in the region, and writes both to the job summary with their price and size.
- `apply` runs only when the **apply** box was ticked and the plan has changes. It plans again and stops if the resource changes differ from the reviewed plan (SHA-256 of `resource_changes`), so the second approval applies exactly what was reviewed. No plan file is uploaded: artifacts of a public repository are downloadable and plan files can carry sensitive values. Logs and the summary are public too; Terraform redacts sensitive values (the bucket access key) and nothing else in the plan is secret.
- **replace_instance** adds `-replace=aws_lightsail_instance.web` to both plans: a new, empty server that runs the launch script again (Terraform otherwise ignores changes to it). Everything on the old disk is lost; the static IP is kept and re-attached. The plan replaces the instance, the static IP attachment and the public ports (`replace_triggered_by`): `3 to add, 3 to destroy`, in one apply.
- A run with nothing to change must say `No changes`. The port rules state their sources explicitly (`0.0.0.0/0`, `::/0`); left unset, AWS fills them in and every plan showed a replacement of the ports.
- Concurrency group `lightsail`, shared with the future deploy workflow: Terraform owns the public ports (80/443), so an apply during a deploy would close the temporary SSH rule.
- Outputs (static IP for DNS, instance, bucket) go to the summary of the apply job. The bucket access key stays in the state; it reaches the server with the deploy (D6).

## Deploy

Workflow `.github/workflows/deploy.yml` (D6, D-066). Runs on every push to `main`; **Run workflow** with `image_tag` (a full commit SHA already built) redeploys that release, which is the manual rollback.

```mermaid
flowchart LR
  push[push to main] --> build[build: api, web, caddy<br>tag = commit SHA + latest<br>push to ghcr.io]
  build --> open[open 22 in Lightsail<br>for the runner IP /32]
  open --> copy[copy deploy/ to<br>/opt/ams/deploy]
  copy --> run[server-deploy.sh:<br>pull, up --wait,<br>commit check]
  run -->|fails| rb[automatic rollback<br>to previous release]
  run --> close[close 22<br>always]
  rb --> close
  close --> https[check https://STAGING_HOST<br>/api/system/info = SHA]
```

- **SSH exposure (Q-004, D-062):** port 22 stays closed in the Lightsail firewall. The job assumes the AWS role `ams-github-deploy` through GitHub OIDC (it may only open/close ports and read the instance), opens 22 **only for the runner IPv4 /32**, connects as `deploy` with the dedicated key (host key pinned by `SSH_KNOWN_HOSTS`, `StrictHostKeyChecking yes`; both secrets are stripped of CRLF and validated first, and only their public fingerprints are logged; if SSH does not answer, the job prints the last SSH error and the instance firewall rules) and closes the port in a step that runs even when the deploy fails.
- **Registry:** images `ghcr.io/speedcubingmadrid/ams-{api,web,caddy}`, built and pushed by BuildKit (`docker buildx build --push`; a plain `docker push` of the caddy image was denied after cross-mounting a shared empty layer from another organisation package), tags = commit SHA and `latest`, OCI labels `source`, `revision`, `created`. Packages stay private: the server logs in to ghcr.io with the deploy job's short-lived `GITHUB_TOKEN` (`packages: read`) only for the deploy and logs out after.
- **On the server** ([`deploy/scripts/server-deploy.sh`](../../deploy/scripts/server-deploy.sh)): the first deploy creates `/opt/ams/.env` (mode 600) with **random secrets generated on the server** (database password, ALTCHA key, cache purge secret), staging mode and the site host; it is never overwritten and never leaves the server. `/opt/ams/release.env` holds the running tag, `release.prev.env` the previous one. The script pulls, runs `docker compose up -d --wait` (container health checks), reloads Caddy and checks that `/api/system/info` reports the new commit (`App__CommitSha = IMAGE_TAG`, read from inside the Docker network). Any failure: automatic rollback to the previous release and a red run. Only the running and the previous release images are kept.
- **Migrations** run at API start and are **not** rolled back: keep them backwards compatible (expand first, drop in a later release).
- **Concurrency group `lightsail`**, shared with `terraform.yml`: Terraform owns the public ports and would close the temporary SSH rule.
- **Tested** 2026-12-10 in an isolated Docker-in-Docker host with the real images: first deploy (`.env` created, 4 services healthy, commit reported), update A to B (previous kept, older images removed) and a failing release (automatic rollback, exit 1). `AMS_ROOT` and `AMS_SKIP_PULL` exist only for this local test. First real deploy to staging on 2026-12-10 (commit `20abe6f`).
- ZAP baseline: run by hand after a deploy (**Actions → ZAP baseline**, target `https://new.speedcubingmadrid.org`, allowed by the variable `ZAP_ALLOWED_HOSTS`). First run 2026-12-10, see [security](security.md#zap-baseline-on-staging-2026-12-10). The nightly backup is installed on the server ([operations](operations.md#backup)).

