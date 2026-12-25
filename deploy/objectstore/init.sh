#!/bin/sh
# Creates the application key, the buckets and their CORS rules through the Garage admin API v2. Safe to repeat.
set -eu

secret() { cat "/run/secrets/$1"; }

# admin METHOD PATH [JSON]
admin() {
  if [ $# -eq 3 ]; then
    set -- "$1" "$2" --json "$3"
  fi
  method=$1 path=$2
  shift 2
  curl --silent --show-error --fail-with-body --max-time 10 --request "$method" \
    --header "Authorization: Bearer $(secret objectstore_admin_token)" "$@" "http://objectstore:3903$path"
}

access_key=$(secret objectstore_access_key)

if ! admin GET "/v2/GetKeyInfo?id=$access_key" >/dev/null 2>&1; then
  admin POST /v2/ImportKey "{\"name\": \"chat-core\", \"accessKeyId\": \"$access_key\",
    \"secretAccessKey\": \"$(secret objectstore_secret_key)\"}" >/dev/null
  echo "Imported the application key"
fi

for bucket in uploads media; do
  if ! info=$(admin GET "/v2/GetBucketInfo?globalAlias=$bucket" 2>/dev/null); then
    info=$(admin POST /v2/CreateBucket "{\"globalAlias\": \"$bucket\"}")
    echo "Created bucket $bucket"
  fi
  id=$(printf '%s' "$info" | tr -d '\n' | sed -n 's/^{ *"id": *"\([0-9a-f]\{64\}\)".*/\1/p')
  [ -n "$id" ] || { echo "No id in the answer for bucket $bucket" >&2; exit 1; }

  admin POST /v2/AllowBucketKey "{\"bucketId\": \"$id\", \"accessKeyId\": \"$access_key\",
    \"permissions\": {\"read\": true, \"write\": true, \"owner\": false}}" >/dev/null
  # Only the application's origin may use the bucket from a browser (ADR-0024).
  admin POST "/v2/UpdateBucket?id=$id" "{\"corsRules\": [{\"AllowedOrigin\": [\"$ALLOWED_ORIGIN\"],
    \"AllowedMethod\": [\"GET\", \"POST\"], \"AllowedHeader\": [\"*\"], \"MaxAgeSeconds\": 600}]}" >/dev/null
done

echo "Object storage is ready"
