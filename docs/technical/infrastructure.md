# Infrastructure

> **Status: defaults, pending review.** Everything below was written with sensible defaults and has **not** been tuned or applied to real infrastructure (no AWS calls, no `terraform apply`, no images pushed). Items to review are marked `INFRA-REVIEW` in the files and listed at the end.

## Topology

```mermaid
flowchart LR
  U[Browser] -->|HTTPS 443| C[Caddy]
  subgraph Server["Lightsail instance (Ubuntu 24.04, 2 GB, eu-south-2)"]
    C -->|"pages"| W[web: Astro on Node]
    C -->|"/api /admin /webhooks /health /openapi"| A[api: .NET 10]
    W -->|"server-side fetch"| A
    A --> D[(db: PostgreSQL 17)]
  end
  A --> B[(Lightsail bucket)]
```

Only Caddy publishes ports (80/443). `db` lives on an `internal: true` network shared only with `api`.

## Files

| Path | Purpose |
| --- | --- |
| `deploy/docker/api.Dockerfile` | Multi-stage .NET 10 build (context = repo root), runtime `aspnet:10.0`, user `app`, port 8080. Commented placeholder for the panel build stage (M4.1) |
| `deploy/docker/web.Dockerfile` | Node 24 build of `web/`, runtime `node:24-slim`, user `node`, port 4321 |
| `deploy/docker-compose.yml` | Production-shaped stack: caddy, api, web, db |
| `deploy/docker-compose.dev.yml` | Local override: builds images, publishes db on 127.0.0.1:5432, Mailpit, `stripe-cli` (profile `tools`) |
| `deploy/Caddyfile` | Routing, security headers, JSON access log with masked IPs |
| `deploy/scripts/`, `deploy/systemd/` | Backup/restore, disk alert (see [operations.md](operations.md)) |
| `infra/terraform/` | Lightsail instance, static IP, ports, bucket, launch script (see its README) |
| `.github/workflows/ci.yml` | CI (see [ci-cd.md](ci-cd.md)) |

## Compose defaults

| Service | Memory | Hardening |
| --- | --- | --- |
| caddy | 100 MB | only published ports |
| api | 600 MB, `DOTNET_gcServer=0`, `DOTNET_GCHeapHardLimit=0x1E000000` | read-only FS, tmpfs `/tmp`, `no-new-privileges`, non-root |
| web | 350 MB, `NODE_OPTIONS=--max-old-space-size=256` | same as api |
| db | 600 MB, `shared_buffers=256MB`, `work_mem=4MB`, `max_connections=30` | internal network only |

All services log with `json-file` rotation (10 MB x 5). Images: `ghcr.io/speedcubingmadrid/ams-api` and `ams-web`, tag `${IMAGE_TAG:-latest}`.

Healthchecks: the runtime images have no curl/wget, so they are defined in compose. `api` uses bash `/dev/tcp` against `/health` (liveness); `web` uses `node -e fetch(...)`.

## Caddy

`{$SITE_ADDRESS}` site; `localhost` gets an internal-CA certificate automatically, real hostnames get Let's Encrypt. `/_internal/*` answers 404 (internal endpoints only reachable inside the Docker network). Routes `/api/*`, `/webhooks/*`, `/admin*`, `/health*`, `/openapi/*` to `api:8080`, everything else to `web:4321`. Headers: HSTS (1 year, no preload yet), `nosniff`, `X-Frame-Options`, Referrer-Policy, Permissions-Policy, COOP/CORP `same-origin`; the CSP of the panel comes from Caddy, the public site's from Astro and the API's from the API (see [security](security.md)). Request bodies are limited (1 MB; 21 MB only for the member-document upload). `/.well-known/security.txt` is answered by Caddy. `X-Robots-Tag: noindex, nofollow` when env `MODE=staging`. Access log is JSON with IPs masked (`ip_mask`) and cookies/authorization headers removed.

## Terraform

Instance (`ubuntu_24_04`, bundle in variable `bundle_id`) with daily automatic snapshots at 04:00 UTC (Lightsail keeps 7), static IP, public ports 80/443, bucket `ams-web-storage-<account-id>` + access key (sensitive outputs), S3 backend with `use_lockfile`. Applied only by `.github/workflows/terraform.yml` ([ci-cd](ci-cd.md#terraform-terraformyml)). Alarms are not declared because the provider support is unverified (fallback in `alarms.tf`).

**Launch script, not cloud-config.** Lightsail prepends its own `#!/bin/sh` script (SSH CA for the browser client) to the user data, and cloud-init runs the whole thing as one shell script, so a `#cloud-config` document never applies (first server, 2026-12-09: nothing was configured). `infra/terraform/launch-script.sh.tftpl` is POSIX sh, runs once as root at creation, stops at the first error (`set -eu`) and writes `/var/lib/ams/bootstrap.done` at the end; its output is in `/var/log/cloud-init-output.log`. It sets timezone Europe/Madrid, applies updates, installs ufw, fail2ban, unattended upgrades, age, Docker (official repository) and the AWS CLI (snap, linked into `/usr/local/bin` because systemd units do not have `/snap/bin` in `PATH`; there is no `awscli` apt package on 24.04), creates user `deploy` (group `docker`, ed25519 deploy key only; no Lightsail key pair resource because Lightsail documents only RSA for imported keys), disables root/password SSH, enables ufw (22/80/443 at host level; the Lightsail firewall exposes only 80/443), a 2 GB swap and `/opt/ams/{deploy,data,keys,backups}`. The `ubuntu` user (sudo) is untouched and keeps the Lightsail default key pair of the region: emergency access only for an AWS administrator ([operations](operations.md#emergency-ssh-access)), never the CI key.

Terraform ignores later changes to the script (`ignore_changes = [user_data]`). To apply a new version, rebuild the server with `terraform.yml` → **replace_instance** (new empty disk; the static IP is kept). Test a change before merging: render it with the two variables, prepend a `#!/bin/sh` line, `shellcheck -s sh`, and run it in an `ubuntu:24.04` container with stubs for `systemctl`, `timedatectl`, `snap`, `ufw`, `sysctl`, `swapon`, `fallocate`, `mkswap` (and `openssh-server` installed).

## INFRA-REVIEW list

| ID | Item | Files |
| --- | --- | --- |
| IR-01 | Memory limits, GC limit, Postgres tuning, log rotation, image pinning | `deploy/docker-compose.yml`, `deploy/docker-compose.dev.yml`, `deploy/docker/*.Dockerfile` |
| IR-02 | Caddy headers/CSP, TLS behaviour on real host, log masking | `deploy/Caddyfile` |
| IR-03 | Bundle ids, region/AZ, ports, bucket, alarms, provider versions, state bucket | `infra/terraform/*.tf`, `terraform.tfvars.example` |
| IR-04 | Server launch script (hardening) | `infra/terraform/launch-script.sh.tftpl` |
| IR-05 | Backup/restore scripts, systemd units, disk alert | `deploy/scripts/*`, `deploy/systemd/*` |
| IR-06 | Deploy workflow and server deploy script (D-066) | `.github/workflows/deploy.yml`, `deploy/scripts/server-deploy.sh` |
| IR-07 | CI action pinning to SHAs | `.github/workflows/ci.yml` |
