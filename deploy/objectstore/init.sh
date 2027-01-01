#!/bin/sh
# Creates the keys of the api and of the worker, the buckets and their CORS rules through the Garage admin API v2. Safe to repeat.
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

for role in api worker; do
  access_key=$(secret "objectstore_${role}_access_key")
  if ! admin GET "/v2/GetKeyInfo?id=$access_key" >/dev/null 2>&1; then
    admin POST /v2/ImportKey "{\"name\": \"chat-core-$role\", \"accessKeyId\": \"$access_key\",
      \"secretAccessKey\": \"$(secret "objectstore_${role}_secret_key")\"}" >/dev/null
    echo "Imported the key of $role"
  fi
done

# The key that both roles shared before STORY-0701 must not work any more.
# In a variable first, so that a failed request stops the script.
keys=$(admin GET /v2/ListKeys)
for old in $(printf '%s' "$keys" | tr -d ' \n' | tr '{' '\n' | grep '"name":"chat-core"' |
  sed -n 's/.*"id":"\(GK[0-9a-f]*\)".*/\1/p'); do
  admin POST "/v2/DeleteKey?id=$old" >/dev/null
  echo "Deleted the shared key"
done

# allow ROLE BUCKET_ID READ WRITE: exactly these permissions, also when there were more before.
allow() {
  key=$(secret "objectstore_$1_access_key")
  admin POST /v2/DenyBucketKey "{\"bucketId\": \"$2\", \"accessKeyId\": \"$key\",
    \"permissions\": {\"read\": $([ "$3" = true ] && echo false || echo true),
      \"write\": $([ "$4" = true ] && echo false || echo true), \"owner\": true}}" >/dev/null
  admin POST /v2/AllowBucketKey "{\"bucketId\": \"$2\", \"accessKeyId\": \"$key\",
    \"permissions\": {\"read\": $3, \"write\": $4, \"owner\": false}}" >/dev/null
}

for bucket in uploads media; do
  if ! info=$(admin GET "/v2/GetBucketInfo?globalAlias=$bucket" 2>/dev/null); then
    info=$(admin POST /v2/CreateBucket "{\"globalAlias\": \"$bucket\"}")
    echo "Created bucket $bucket"
  fi
  id=$(printf '%s' "$info" | tr -d '\n' | sed -n 's/^{ *"id": *"\([0-9a-f]\{64\}\)".*/\1/p')
  [ -n "$id" ] || { echo "No id in the answer for bucket $bucket" >&2; exit 1; }

  # ADR-0021 §3. The api signs the forms for uploads and the links to files, and checks what has arrived; the worker reads
  # that and writes the processed copies.
  case $bucket in
    uploads) allow api "$id" true true; allow worker "$id" true false ;;
    media) allow api "$id" true false; allow worker "$id" false true ;;
  esac
  # Only the application's origin may use the bucket from a browser (ADR-0024).
  admin POST "/v2/UpdateBucket?id=$id" "{\"corsRules\": [{\"AllowedOrigin\": [\"$ALLOWED_ORIGIN\"],
    \"AllowedMethod\": [\"GET\", \"POST\"], \"AllowedHeader\": [\"*\"], \"MaxAgeSeconds\": 600}]}" >/dev/null
done

echo "Object storage is ready"
