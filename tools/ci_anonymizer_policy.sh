#!/usr/bin/env bash
set -euo pipefail
api=$1 admin=$2 csrf=$3 user=$4 usercsrf=$5
url="$api/api/v1/settings/anonymizer/policy"
test "$(curl -s -o /dev/null -w '%{http_code}' "$url")" = 401
initial=$(curl -fsS -b "$admin" "$url")
echo "$initial" | python3 -c 'import json,sys; p=json.load(sys.stdin); assert len(p["categories"])==31 and p["categories"]["password"] and not p["reversibleSecrets"]'
payload=$(echo "$initial" | python3 -c 'import json,sys; p=json.load(sys.stdin);p["categories"]["ticket"]=True;p["terms"]=["Example Organisation | EO"];print(json.dumps(p))')
test "$(curl -s -o /dev/null -w '%{http_code}' -b "$user" -X PUT -H "X-CSRF-TOKEN: $usercsrf" -H 'Content-Type: application/json' -d "$payload" "$url")" = 403
test "$(curl -s -o /dev/null -w '%{http_code}' -b "$admin" -X PUT -H 'Content-Type: application/json' -d "$payload" "$url")" = 400
test "$(curl -s -o /dev/null -w '%{http_code}' -b "$admin" -X PUT -H "X-CSRF-TOKEN: $csrf" -H 'Content-Type: application/json' -d '{"categories":{},"terms":[],"reversibleSecrets":false,"accentInsensitive":true}' "$url")" = 400
test "$(curl -s -o /dev/null -w '%{http_code}' -b "$admin" -X PUT -H "X-CSRF-TOKEN: $csrf" -H 'Content-Type: application/json' -d "$payload" "$url")" = 204
curl -fsS -b "$user" "$url" | python3 -c 'import json,sys;p=json.load(sys.stdin);assert p["categories"]["ticket"] and p["terms"]==["Example Organisation | EO"] and not p["reversibleSecrets"]'
test "$(curl -s -o /dev/null -w '%{http_code}' -b "$user" "$api/api/v1/settings/anonymizer/terms")" = 410
test "$(curl -s -o /dev/null -w '%{http_code}' -b "$admin" -X PUT -H "X-CSRF-TOKEN: $csrf" -H 'Content-Type: application/json' -d "$initial" "$url")" = 204
echo 'CI checkpoint: central anonymizer policy admin/user/CSRF passed'
