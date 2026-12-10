#!/usr/bin/env bash
# Restore a database backup produced by backup-db.sh into the live `db` service.
# INFRA-REVIEW (IR-05): the server restore drill is pending (M6.5); the local drill is in docs/technical/operations.md.
#
# Usage: restore-db.sh <db-backup.dump.age> <age-identity-file>
# The age identity (private key) is kept offline by two board members: copy it to the server only for the restore and
# delete it afterwards. The key ring, member documents and .env are in files-*.tar.age (see operations.md#restore).
# WARNING: drops and recreates objects in the target database (pg_restore --clean).
set -euo pipefail

if [ "$#" -ne 2 ]; then
  echo "usage: $0 <db-backup.dump.age> <age-identity-file>" >&2
  exit 2
fi

backup="$1"
identity="$2"
ROOT="${AMS_ROOT:-/opt/ams}"
POSTGRES_USER="${POSTGRES_USER:-ams}"
POSTGRES_DB="${POSTGRES_DB:-ams}"

# Same project name and env files as server-deploy.sh.
compose() {
  docker compose --project-name ams --env-file "$ROOT/.env" --env-file "$ROOT/release.env" \
    -f "$ROOT/deploy/docker-compose.yml" "$@"
}

[ -f "$backup" ] || { echo "backup not found: $backup" >&2; exit 1; }
[ -f "$identity" ] || { echo "identity not found: $identity" >&2; exit 1; }

echo "This will overwrite database '$POSTGRES_DB'. Type the database name to continue:"
read -r answer
[ "$answer" = "$POSTGRES_DB" ] || { echo "aborted"; exit 1; }

echo "[restore] stopping api"
compose stop api

echo "[restore] restoring"
age -d -i "$identity" "$backup" \
  | compose exec -T db pg_restore -U "$POSTGRES_USER" -d "$POSTGRES_DB" --clean --if-exists --no-owner

echo "[restore] starting api"
compose start api
echo "[restore] done. Restore the key ring from files-*.tar.age too if the server was rebuilt (operations.md#restore)."
