#!/usr/bin/env bash
# Walks the main flow against a running API: register, create a flag, evaluate it, read its history.
# Usage: scripts/smoke-test.sh [base-url]     Needs curl and jq.
set -euo pipefail
base="${1:-http://localhost:8080}/v1"
email="smoke-$(date +%s)-$RANDOM@example.com"

token=$(curl -fsS "$base/auth/register" -H 'Content-Type: application/json' \
  -d "{\"organizationName\":\"Smoke\",\"email\":\"$email\",\"password\":\"smoke-test-password\"}")
org=$(jq -r .organizationId <<<"$token")
token=$(jq -r .token <<<"$token")

api() { curl -fsS -H "Authorization: Bearer $token" -H 'Content-Type: application/json' "$@"; }
projects="$base/organizations/$org/projects"
project="$projects/$(api "$projects" -d '{"key":"web","name":"Web"}' | jq -r .id)"
env_id=$(api "$project/environments" -d '{"key":"prod","name":"Production"}' | jq -r .id)
api "$project/flags" -d '{"key":"new-ui","name":"New UI"}' >/dev/null
api -X PUT "$project/flags/new-ui/environments/prod" \
  -d '{"enabled":true,"rules":[{"conditions":[{"attribute":"country","operator":"In","values":["US"]}]}]}' >/dev/null
key=$(api "$project/environments/$env_id/api-keys" -d '{"name":"smoke"}' | jq -r .key)

evaluate() { curl -fsS -H "X-Api-Key: $key" "$base/flags/evaluate?flag=new-ui&userId=u1&country=$1" | jq -r .value; }
[[ $(evaluate US) == true ]] || { echo "FAIL: US user should get the flag"; exit 1; }
[[ $(evaluate FR) == false ]] || { echo "FAIL: FR user should not get the flag"; exit 1; }
[[ $(api "$project/flags/new-ui/history" | jq .total) == 2 ]] || { echo "FAIL: expected 2 history entries"; exit 1; }
echo "Smoke test passed."
