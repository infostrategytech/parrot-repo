#!/usr/bin/env bash
# Sends a test push to your own phones and prints what happened (sent, or why not).
#
#   tools/test-push.sh                         signs in (asks for email and password), then sends
#   PARROT_TOKEN=<token> tools/test-push.sh    uses a session token you already have
#   PARROT_API=http://localhost:5000 tools/test-push.sh   another API (default: production)
#
# Sign in on the phone first and close the app: an open app shows it in the app, not as a system notification.
set -euo pipefail

api="${PARROT_API:-https://api.parrot.irechargetech.com}"
api="${api%/}"
token="${PARROT_TOKEN:-}"

json_field() { # json_field <name>: a top-level string field from the JSON on stdin
  if command -v jq >/dev/null 2>&1; then jq -r --arg k "$1" '.[$k] // empty'
  else python3 -c 'import json,sys; v=json.load(sys.stdin).get(sys.argv[1]); print(v if isinstance(v,str) else "")' "$1"; fi
}

if [[ -z "$token" ]]; then
  read -r -p "Email or phone: " identifier
  read -r -s -p "Password: " password; echo
  body=$(python3 -c 'import json,sys; print(json.dumps({"identifier": sys.argv[1], "password": sys.argv[2]}))' "$identifier" "$password")
  login=$(curl -sS -X POST "$api/api/auth/login" -H "Content-Type: application/json" --data-binary @- <<<"$body")
  token=$(printf '%s' "$login" | json_field token)
  if [[ -z "$token" ]]; then
    if printf '%s' "$login" | grep -q twoFactor; then
      echo "This account asks for an emailed code, which this script can't enter." >&2
      echo "Sign in on the web, copy the session token, and run: PARROT_TOKEN=<token> $0" >&2
    else
      echo "Sign-in failed: $login" >&2
    fi
    exit 1
  fi
fi

out=$(mktemp)
status=$(curl -sS -o "$out" -w '%{http_code}' -X POST "$api/api/notifications/test" -H "Authorization: Bearer $token")
result=$(cat "$out"); rm -f "$out"
case "$status" in
  200) printf '%s\n' "$result" ;;
  401) echo "The token wasn't accepted (expired?). Sign in again." >&2; exit 1 ;;
  404) echo "$api has no test endpoint: it's running code from before it was added. Deploy main first." >&2; exit 1 ;;
  429) echo "Too many test pushes: 10 per 10 minutes. Wait a few minutes." >&2; exit 1 ;;
  *) echo "HTTP $status: $result" >&2; exit 1 ;;
esac
