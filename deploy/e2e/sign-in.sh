#!/usr/bin/env bash
# Signs in to the compose stack's Keycloak realm and checks flock's answers.
# Run after `docker compose up -d --build`. Used by CI as the sprint 1 regression test.
set -euo pipefail

FLOCK=${FLOCK:-http://localhost:8080}
KEYCLOAK=${KEYCLOAK:-http://localhost:8081}
REALM="$KEYCLOAK/realms/flock"

wait_for() {
  for _ in $(seq 1 90); do
    curl -fsS -o /dev/null "$1" && return 0
    sleep 2
  done
  echo "timed out waiting for $1" >&2
  return 1
}

token() {
  curl -fsS "$REALM/protocol/openid-connect/token" \
    -d grant_type=password -d client_id=flock-web -d scope=openid \
    -d username="$1" -d password="$1" | jq -r .access_token
}

expect() { # expect <status> <description> <curl args...>
  local want=$1 what=$2; shift 2
  local got
  got=$(curl -sS -o /tmp/flock-e2e-body -w '%{http_code}' "$@")
  if [[ "$got" != "$want" ]]; then
    echo "FAIL: $what: expected $want, got $got"; cat /tmp/flock-e2e-body; echo
    exit 1
  fi
  echo "ok: $what ($got)"
}

wait_for "$FLOCK/health/ready"
wait_for "$REALM/.well-known/openid-configuration"

keeper=$(token keeper)
lead=$(token lead)
cyber=$(token cyber)
dev=$(token dev)
newcomer=$(token newcomer)

expect 200 "the web app is served" "$FLOCK/"
expect 200 "sign-in options are public" "$FLOCK/api/v1/auth/providers"
expect 401 "status needs sign-in" "$FLOCK/api/v1/status?purl=pkg:npm/left-pad@1.3.0"
role_check() { # role_check <who> <token> <jq test>
  expect 200 "$1 signs in" -H "Authorization: Bearer $2" "$FLOCK/api/v1/me"
  jq -e "$3" /tmp/flock-e2e-body >/dev/null || { echo "FAIL: $1's Keycloak roles weren't mapped"; cat /tmp/flock-e2e-body; exit 1; }
}
role_check keeper "$keeper" '.roles == ["flock.super-admin"] and (.permissions | index("flock.manage-secrets")) and (.permissions | index("flock.review") | not)'
role_check lead "$lead" '.roles == ["flock.team-lead"] and (.permissions | index("flock.review"))'
role_check cyber "$cyber" '.roles == ["flock.cyber-lead"] and (.permissions | index("flock.assess"))'
role_check dev "$dev" '.roles == ["flock.developer"] and (.permissions | index("flock.request")) and (.permissions | index("flock.review") | not)'
expect 403 "keeper holds the keys but can't approve" -H "Authorization: Bearer $keeper" "$FLOCK/api/v1/review/queue"
expect 200 "dev can read the flock" -H "Authorization: Bearer $dev" "$FLOCK/api/v1/status?purl=pkg:npm/left-pad@1.3.0"
expect 200 "newcomer signs in" -H "Authorization: Bearer $newcomer" "$FLOCK/api/v1/me"
jq -e '.roles == []' /tmp/flock-e2e-body >/dev/null || { echo "FAIL: newcomer has roles"; exit 1; }
expect 403 "newcomer can't read the flock yet" -H "Authorization: Bearer $newcomer" "$FLOCK/api/v1/status?purl=pkg:npm/left-pad@1.3.0"
IFS=. read -r head body sig <<<"$dev"
[[ ${sig:0:1} == A ]] && first=B || first=A
expect 401 "a tampered token is rejected" -H "Authorization: Bearer $head.$body.$first${sig:1}" "$FLOCK/api/v1/me"

echo "sign-in regression passed"
