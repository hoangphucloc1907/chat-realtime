#!/usr/bin/env bash
# Proves that gitleaks, called as in ci.yml, finds a secret that a later commit removed. The value is random and made up at
# run time, in a temporary repository. Usage: bash scripts/check-gitleaks.sh, with gitleaks on the PATH.
set -euo pipefail

config="$(cd "$(dirname "$0")/.." && pwd)/.gitleaks.toml"
repo="$(mktemp -d)"
trap 'rm -rf "$repo"' EXIT
cd "$repo"
cp "$config" .gitleaks.toml

commit() { git add . && git -c user.name=ci -c user.email=ci@example.invalid commit -qm "$1"; }
scan() { gitleaks git --no-banner --redact --log-opts=--all . 2>&1; }

git init -q
commit clean
scan > /dev/null || { echo '::error::gitleaks reports a clean repository'; exit 1; }

echo "token = \"ghp_$(head -c 512 /dev/urandom | base64 | tr -dc 'A-Za-z0-9' | cut -c1-36)\"" > settings.txt
commit 'add the made-up token'
rm settings.txt
commit 'remove it'

status=0
output="$(scan)" || status=$?
if [ "$status" -ne 1 ] || ! grep -q 'leaks found: 1' <<< "$output"; then
  echo "::error::gitleaks did not find the made-up token (exit $status)"
  exit 1
fi
echo 'gitleaks found the made-up token in an older commit.'
