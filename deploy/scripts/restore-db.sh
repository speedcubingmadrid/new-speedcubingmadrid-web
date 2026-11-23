#!/usr/bin/env bash
# Restore a database backup produced by backup-db.sh.
# INFRA-REVIEW (IR-05): UNTESTED on real infrastructure. The restore drill is scheduled for M6.5.
#
# Usage: restore-db.sh <db-backup.dump.age> <age-identity-file>
# The age identity (private key) is kept offline by two board members.
# WARNING: drops and recreates objects in the target database (pg_restore --clean).
set -euo pipefail

if [ "$#" -ne 2 ]; then
  echo "usage: $0 <db-backup.dump.age> <age-identity-file>" >&2
  exit 2
fi

backup="$1"
identity="$2"
COMPOSE_FILE="${COMPOSE_FILE:-/opt/ams/deploy/docker-compose.yml}"
POSTGRES_USER="${POSTGRES_USER:-ams}"
POSTGRES_DB="${POSTGRES_DB:-ams}"

[ -f "$backup" ] || { echo "backup not found: $backup" >&2; exit 1; }
[ -f "$identity" ] || { echo "identity not found: $identity" >&2; exit 1; }

echo "This will overwrite database '$POSTGRES_DB'. Type the database name to continue:"
read -r answer
[ "$answer" = "$POSTGRES_DB" ] || { echo "aborted"; exit 1; }

echo "[restore] stopping api"
docker compose -f "$COMPOSE_FILE" stop api

echo "[restore] restoring"
age -d -i "$identity" "$backup" \
  | docker compose -f "$COMPOSE_FILE" exec -T db \
      pg_restore -U "$POSTGRES_USER" -d "$POSTGRES_DB" --clean --if-exists --no-owner

echo "[restore] starting api"
docker compose -f "$COMPOSE_FILE" start api
echo "[restore] done. Remember to restore the Data Protection key ring (keys-*.tar.age) if needed."
