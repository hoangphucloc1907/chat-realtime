#!/bin/bash
# Runs roles.sql with the passwords from the secret files.
set -euo pipefail

secret() {
  # An empty password would clear the one that is set.
  [ -s "/run/secrets/$1" ] || { echo "The secret $1 is missing or empty" >&2; return 1; }
  cat "/run/secrets/$1"
}

PGPASSWORD=$(secret postgres_password)
APP_PASSWORD=$(secret db_app_password)
MIGRATOR_PASSWORD=$(secret db_migrator_password)
export PGPASSWORD APP_PASSWORD MIGRATOR_PASSWORD

# \getenv takes the value literally, whatever characters it contains, and keeps it out of the process list.
psql --quiet --host postgres --username postgres --dbname chatcore --set ON_ERROR_STOP=on \
  --command '\getenv app_password APP_PASSWORD' \
  --command '\getenv migrator_password MIGRATOR_PASSWORD' \
  --file /roles.sql
