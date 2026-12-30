#!/usr/bin/env bash
# Runs ON THE SERVER as the `deploy` user, called by .github/workflows/deploy.yml over SSH (D6, D-066).
#
#   server-deploy.sh <image-tag> <site-host>
#
# Layout (created by the launch script, owned by `deploy`):
#   /opt/ams/deploy/       docker-compose.yml, Caddyfile, scripts/, systemd/  (copied from the repo on every deploy)
#   /opt/ams/.env          runtime settings and secrets. Created HERE on the first deploy with random secrets
#                          generated on the server; never overwritten, never sent anywhere. Edit it by hand to add
#                          Stripe/Google/mail settings later (Lightsail console SSH as `ubuntu`, then sudo).
#   /opt/ams/release.env   IMAGE_TAG of the running release; release.prev.env keeps the previous one for rollback.
#   /opt/ams/status/       host status files mounted read-only into the API (backup heartbeat, analytics).
#
# Steps: pull the images of <image-tag>, start them (`up --wait` = container health checks), reload Caddy, then check
# that the API reports App__CommitSha == <image-tag>. On any failure it rolls back to the previous release (when there
# is one) and exits non-zero. Database migrations run at API start and are not rolled back: keep migrations
# backwards compatible (expand first, remove in a later release).
#
# Images must already be pulled-allowed: the workflow logs in to ghcr.io before calling this script and logs out after.
# INFRA-REVIEW (IR-06).
set -euo pipefail

TAG="${1:?usage: server-deploy.sh <image-tag> <site-host>}"
SITE_HOST="${2:?usage: server-deploy.sh <image-tag> <site-host>}"
[[ "$TAG" =~ ^[0-9a-f]{40}$ ]] || { echo "image tag must be a full commit SHA" >&2; exit 2; }
[[ "$SITE_HOST" =~ ^[a-z0-9.-]+$ ]] || { echo "invalid site host" >&2; exit 2; }

# AMS_ROOT and AMS_SKIP_PULL exist only to test this script locally with images built on the machine.
ROOT="${AMS_ROOT:-/opt/ams}"
ENV_FILE="$ROOT/.env"
RELEASE="$ROOT/release.env"
PREVIOUS="$ROOT/release.prev.env"
COMPOSE_FILE="$ROOT/deploy/docker-compose.yml"
IMAGE_PREFIX="ghcr.io/speedcubingmadrid/ams-"

compose() {
  docker compose --project-name ams --env-file "$ENV_FILE" --env-file "$RELEASE" -f "$COMPOSE_FILE" "$@"
}

log() { echo "[deploy] $*"; }

# ---- first deploy: server-side settings and secrets ----------------------------------------------------------------
if [ ! -f "$ENV_FILE" ]; then
  log "creating $ENV_FILE (first deploy, secrets generated on the server)"
  secret() { openssl rand -hex 32; }
  umask 077
  cat >"$ENV_FILE" <<EOF
# Created by server-deploy.sh on $(date -u +%Y-%m-%dT%H:%M:%SZ). Server-only: never commit or copy it elsewhere.
# Staging mode until the cutover (docs/technical/environments.md). Add Stripe test keys, Google and mail settings here.
App__Mode=Staging
MODE=staging
PUBLIC_MODE=staging
SITE_ADDRESS=$SITE_HOST
PUBLIC_SITE_URL=https://$SITE_HOST
App__PublicBaseUrl=https://$SITE_HOST
POSTGRES_USER=ams
POSTGRES_DB=ams
POSTGRES_PASSWORD=$(secret)
Altcha__HmacKey=$(secret)
CACHE_PURGE_SECRET=$(secret)
DataProtection__KeysPath=/keys/dataprotection
# File transport until the Google key is installed (docs/technical/admin-auth.md), then Mail__Transport=Gmail.
# Staging delivers only to Mail__AllowList (empty = nobody).
Mail__Transport=File
Mail__AllowList=
Google__SyncGroups=false
# Members' Google Group: chosen by App__Mode (staging socios-dev@, production notificaciones-socios@); see
# docs/technical/google-groups-and-drive.md. Nothing to set here unless the group names change.
Wca__UserAgent=AMS-Web/1.0 (contact: contacto@speedcubingmadrid.org)
EOF
  umask 022
fi
mkdir -p "$ROOT/status"

current_tag=""
if [ -f "$RELEASE" ]; then
  current_tag="$(sed -n 's/^IMAGE_TAG=//p' "$RELEASE")"
fi

# Called inside `if`/`&&`, where bash ignores `set -e`: every step returns its own failure explicitly.
deploy_tag() {
  echo "IMAGE_TAG=$1" >"$RELEASE" || return 1
  if [ -z "${AMS_SKIP_PULL:-}" ]; then compose pull --quiet || return 1; fi
  compose up -d --remove-orphans --wait --wait-timeout 300 || return 1
  # The Caddyfile is bind-mounted: a changed file needs a reload when the container is not recreated.
  compose exec -T caddy caddy reload --config /etc/caddy/Caddyfile >/dev/null 2>&1 || return 1
}

# The API reports the commit it was built from (App__CommitSha = IMAGE_TAG in docker-compose.yml). Checked from inside
# the Docker network, so the result does not depend on DNS or the TLS certificate; the workflow checks HTTPS separately.
check_tag() {
  local expected=$1 info
  for _ in $(seq 1 20); do
    info="$(compose exec -T web node -e \
      "fetch('http://api:8080/api/system/info').then(r=>r.text()).then(t=>console.log(t)).catch(()=>process.exit(1))" \
      2>/dev/null || true)"
    if printf '%s' "$info" | grep -q "\"commitSha\":\"$expected\""; then
      log "API reports commit $expected"
      return 0
    fi
    sleep 3
  done
  log "API did not report commit $expected (last answer: ${info:-none})"
  return 1
}

rollback() {
  if [ -n "$current_tag" ] && [ "$current_tag" != "$TAG" ]; then
    log "rolling back to $current_tag"
    if deploy_tag "$current_tag" && check_tag "$current_tag"; then
      log "rollback done"
    else
      log "ROLLBACK FAILED: check the server"
    fi
  else
    log "no previous release to roll back to"
  fi
}

log "deploying $TAG (current: ${current_tag:-none})"
if ! (deploy_tag "$TAG" && check_tag "$TAG"); then
  log "deploy of $TAG failed"
  compose ps || true
  compose logs --tail 50 api web caddy || true
  rollback
  exit 1
fi

if [ -n "$current_tag" ] && [ "$current_tag" != "$TAG" ]; then
  echo "IMAGE_TAG=$current_tag" >"$PREVIOUS"
fi

# Keep only the running and the previous release images (disk is 60 GB; each release is ~1 GB).
keep_prev="$(sed -n 's/^IMAGE_TAG=//p' "$PREVIOUS" 2>/dev/null || true)"
docker images --format '{{.Repository}}:{{.Tag}}' \
  | grep "^${IMAGE_PREFIX}" \
  | grep -v -e ":${TAG}\$" ${keep_prev:+-e ":${keep_prev}\$"} \
  | xargs -r docker rmi >/dev/null 2>&1 || true
docker image prune -f >/dev/null

log "release $TAG is live"
