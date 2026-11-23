#!/usr/bin/env bash
# Nightly database backup: pg_dump -Fc -> age -> bucket backups/ -> prune > 30 days -> heartbeat.
# INFRA-REVIEW (IR-05): UNTESTED on real infrastructure. Verify age recipient, bucket
# endpoint/credentials, retention and the Data Protection key ring backup.
#
# Expected environment (from /opt/ams/deploy/.env or the systemd unit):
#   AGE_RECIPIENT     age public key (private key is kept offline by two board members)
#   BUCKET_NAME       Lightsail bucket name
#   AWS_ACCESS_KEY_ID / AWS_SECRET_ACCESS_KEY / AWS_DEFAULT_REGION   bucket access key
#   COMPOSE_FILE      path to docker-compose.yml (default /opt/ams/deploy/docker-compose.yml)
#   BACKUP_DIR        local staging dir (default /opt/ams/backups)
#   KEYS_DIR          Data Protection key ring dir (default /opt/ams/keys)
#   STATUS_DIR        host dir mounted read-only into the api container; the heartbeat goes here (default /opt/ams/status)
set -euo pipefail

: "${AGE_RECIPIENT:?AGE_RECIPIENT is required}"
: "${BUCKET_NAME:?BUCKET_NAME is required}"
COMPOSE_FILE="${COMPOSE_FILE:-/opt/ams/deploy/docker-compose.yml}"
BACKUP_DIR="${BACKUP_DIR:-/opt/ams/backups}"
KEYS_DIR="${KEYS_DIR:-/opt/ams/keys}"
STATUS_DIR="${STATUS_DIR:-/opt/ams/status}"
RETENTION_DAYS="${RETENTION_DAYS:-30}"
POSTGRES_USER="${POSTGRES_USER:-ams}"
POSTGRES_DB="${POSTGRES_DB:-ams}"

stamp="$(date -u +%Y%m%dT%H%M%SZ)"
db_file="$BACKUP_DIR/db-$stamp.dump.age"
keys_file="$BACKUP_DIR/keys-$stamp.tar.age"

mkdir -p "$BACKUP_DIR"
umask 077

echo "[backup] dumping database"
docker compose -f "$COMPOSE_FILE" exec -T db \
  pg_dump -U "$POSTGRES_USER" -d "$POSTGRES_DB" -Fc \
  | age -r "$AGE_RECIPIENT" -o "$db_file"

echo "[backup] archiving key ring"
tar -C "$KEYS_DIR" -cf - . | age -r "$AGE_RECIPIENT" -o "$keys_file"

echo "[backup] uploading"
aws s3 cp "$db_file" "s3://$BUCKET_NAME/backups/$(basename "$db_file")"
aws s3 cp "$keys_file" "s3://$BUCKET_NAME/backups/$(basename "$keys_file")"

echo "[backup] pruning local files older than $RETENTION_DAYS days"
find "$BACKUP_DIR" -type f -name '*.age' -mtime +"$RETENTION_DAYS" -delete

echo "[backup] pruning remote objects older than $RETENTION_DAYS days"
cutoff="$(date -u -d "-$RETENTION_DAYS days" +%Y%m%d)"
aws s3 ls "s3://$BUCKET_NAME/backups/" | awk '{print $4}' | while read -r name; do
  [ -n "$name" ] || continue
  day="$(echo "$name" | sed -E 's/^[a-z]+-([0-9]{8})T.*/\1/')"
  if [[ "$day" =~ ^[0-9]{8}$ ]] && [ "$day" -lt "$cutoff" ]; then
    aws s3 rm "s3://$BUCKET_NAME/backups/$name"
  fi
done

# Heartbeat: the API reads it (Backup__HeartbeatFile=/data/status/backup-last-success, mounted read-only) for the Sistema page.
# Written atomically and world-readable (umask is 077 above, the API container runs as another uid); contains only a timestamp.
mkdir -p "$STATUS_DIR"
chmod 755 "$STATUS_DIR"
date -u +%FT%TZ > "$STATUS_DIR/.backup-last-success.tmp"
chmod 644 "$STATUS_DIR/.backup-last-success.tmp"
mv -f "$STATUS_DIR/.backup-last-success.tmp" "$STATUS_DIR/backup-last-success"
echo "[backup] done"
