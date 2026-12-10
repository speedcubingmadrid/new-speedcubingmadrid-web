#!/usr/bin/env bash
# Installs the Google service account JSON key (domain-wide delegation, docs/technical/admin-auth.md) into the api
# container's key volume (ams_keys, mounted at /keys) and deletes the uploaded copy. Run on the server with sudo:
#
#   sudo /opt/ams/deploy/scripts/install-google-key.sh /home/ubuntu/<downloaded-key>.json
#
# The key never goes into /opt/ams/.env or the repository. It is included in the nightly encrypted backup (files-*.tar.age,
# keys/) like the Data Protection key ring. Set Google__ServiceAccountKeyPath=/keys/google-service-account.json in .env.
set -euo pipefail

ROOT="${AMS_ROOT:-/opt/ams}"
TARGET="/keys/google-service-account.json"
src="${1:?usage: install-google-key.sh <path to the downloaded JSON key>}"

compose() {
  docker compose --project-name ams --env-file "$ROOT/.env" --env-file "$ROOT/release.env" \
    -f "$ROOT/deploy/docker-compose.yml" "$@"
}

[ -r "$src" ] || { echo "[google-key] cannot read $src" >&2; exit 1; }
# Light sanity check without printing the key: a service account key has these fields. The type is matched with a
# regex (any spacing) and not as the literal JSON pair, which Trivy's secret scanner reports as a GCP key.
for field in '"type": *"service_account"' '"private_key"' '"client_email"'; do
  grep -Eq "$field" "$src" || { echo "[google-key] $src does not look like a service account key (missing $field)" >&2; exit 1; }
done

compose cp "$src" "api:$TARGET"
# docker cp creates the file as root; the API runs as `app`.
compose exec -T -u 0 api sh -c "chown app:app '$TARGET' && chmod 600 '$TARGET'"
shred -u "$src" 2>/dev/null || rm -f "$src"

email="$(sed -n 's/.*"client_email": *"\([^"]*\)".*/\1/p' <(compose exec -T api cat "$TARGET") | head -1)"
echo "[google-key] installed $TARGET for $email; the uploaded copy was deleted"
