#!/usr/bin/env bash
# Sprint 3's demo, kept as a regression test against the compose stack (run after
# `docker compose up -d --build`): a developer asks for a lockfile's tree, a reviewer approves
# it in flock, and the same `npm ci` then passes through the gate with the developer's personal
# token. A rejection carries its alternative. Also the sprint 2 gate checks.
set -euo pipefail

FLOCK=${FLOCK:-http://localhost:8080}
KEYCLOAK=${KEYCLOAK:-http://localhost:8081}
REALM="$KEYCLOAK/realms/flock"
PUBLIC_NPM=https://registry.npmjs.org

for _ in $(seq 1 90); do curl -fsS -o /dev/null "$FLOCK/health/ready" && break; sleep 2; done

fail() { echo "FAIL: $*"; exit 1; }

person() { # a person's sign-in token, from the realm's test users
  curl -fsS "$REALM/protocol/openid-connect/token" \
    -d grant_type=password -d client_id=flock-web -d scope=openid \
    -d username="$1" -d password="$1" | jq -r .access_token
}

call() { # call <token> <want status> <method> <path> [json body]; prints the body
  local token=$1 want=$2 method=$3 path=$4 body=${5:-}
  local args=(-sS -o "$work/body" -w '%{http_code}' -X "$method" -H "Authorization: Bearer $token" -H 'Accept: application/json')
  [[ -n $body ]] && args+=(-H 'Content-Type: application/json' --data-binary "$body")
  local got
  got=$(curl "${args[@]}" "$FLOCK$path")
  [[ $got == "$want" ]] || { cat "$work/body"; echo; fail "$method $path: expected $want, got $got"; }
  cat "$work/body"
}

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT

dev=$(person dev)
shepherd=$(person shepherd)
call "$dev" 200 GET /api/v1/me >/dev/null
call "$shepherd" 200 GET /api/v1/me >/dev/null

# A project's lockfile, made against the public registry as docs/npm.md describes.
lockfile_for() { # lockfile_for <dir> <spec>
  mkdir -p "$1"
  echo '{"name":"flock-e2e","version":"1.0.0","private":true}' > "$1/package.json"
  (cd "$1" && npm install "$2" --package-lock-only --registry="$PUBLIC_NPM" --cache "$work/.npm-cache" --no-audit --no-fund >/dev/null)
}
request_for() { # request_for <dir> <project>; prints the request id
  local body
  body=$(jq -n --arg project "$2" --rawfile lockfile "$1/package-lock.json" \
    '{ecosystem: "npm", project: $project, justification: "e2e: sprint 3 demo", lockfile: $lockfile}')
  call "$dev" 201 POST /api/v1/requests "$body" | jq -r .summary.id
}

# 1. A developer asks for left-pad 1.3.0 by handing flock their lockfile.
lockfile_for "$work/app" left-pad@1.3.0
approve_id=$(request_for "$work/app" billing-web)
call "$shepherd" 200 GET /api/v1/review/queue | jq -e --arg id "$approve_id" 'any(.[]; .id == $id)' >/dev/null \
  || fail "the request isn't in the review queue"
echo "ok: the lockfile became a request waiting for review"

# The requester can't approve their own request, and isn't a reviewer anyway.
call "$dev" 403 POST "/api/v1/review/$approve_id/approve" '{}' >/dev/null
echo "ok: a requester can't approve"

# 2. A reviewer rejects another request, pointing to an alternative.
lockfile_for "$work/old" moment@2.30.1
reject_id=$(request_for "$work/old" legacy-web)
call "$shepherd" 200 POST "/api/v1/review/$reject_id/reject" \
  '{"reason":"moment is in maintenance mode.","alternative":"pkg:npm/dayjs@1.11.13"}' | jq -e '.summary.status == "Rejected"' >/dev/null \
  || fail "the rejection wasn't recorded"
call "$dev" 200 GET "/api/v1/status?purl=pkg:npm/moment@2.30.1" \
  | jq -e '.state == "Rejected" and (.alternatives | index("pkg:npm/dayjs@1.11.13"))' >/dev/null \
  || fail "the status doesn't show the rejection's alternative"
echo "ok: a rejection shows its alternative"

# 3. The reviewer approves the first request's whole tree.
call "$shepherd" 200 POST "/api/v1/review/$approve_id/approve" '{"reason":"Small and stable."}' \
  | jq -e '.summary.status == "Approved"' >/dev/null || fail "the approval wasn't recorded"
echo "ok: the reviewer approved the tree"

# 4. The developer makes a personal access token for their laptop, and the same npm ci passes.
pat=$(call "$dev" 201 POST /api/v1/tokens '{"name":"e2e laptop","days":1}' | jq -r .token)
[[ $pat == flock_* ]] || fail "expected a flock_ token, got $pat"
host=${FLOCK#http://}
npmrc() { # npmrc <dir>
  cat > "$1/.npmrc" <<NPMRC
registry=$FLOCK/npm/
//$host/npm/:_authToken=$pat
audit=false
fund=false
update-notifier=false
NPMRC
}
npmrc "$work/app"
(cd "$work/app" && npm ci --cache "$work/.npm-cache-gate" >/dev/null) || fail "npm ci failed after approval"
[[ $(jq -r .version "$work/app/node_modules/left-pad/package.json") == 1.3.0 ]] || fail "left-pad 1.3.0 wasn't installed"
echo "ok: after approval the same npm ci passes through flock, hash verified"

npmrc "$work/old"
if (cd "$work/old" && npm ci --cache "$work/.npm-cache-gate" >"$work/install.log" 2>&1); then
  fail "a rejected version installed"
fi
echo "ok: the rejected tree doesn't install"
status=$(curl -s -o "$work/body" -w '%{http_code}' -H "Authorization: Bearer $pat" "$FLOCK/npm/moment/-/moment-2.30.1.tgz")
[[ $status == 403 ]] || fail "a direct download of a rejected version should be 403, got $status"
grep -q "pkg:npm/dayjs@1.11.13" "$work/body" || { cat "$work/body"; fail "the refusal should name the alternative"; }
echo "ok: a direct download of a rejected version is refused with its alternative"

# A personal token only reads: it can't ask for packages or make more tokens.
call "$pat" 403 POST /api/v1/tokens '{"name":"from a token"}' >/dev/null
echo "ok: a personal token can't make tokens"

# 5. The sprint 2 gate checks, with the personal token.
cd "$work/app"
versions=$(npm view left-pad versions --json)
[[ $(jq -c . <<<"$versions") == '"1.3.0"' || $(jq -c . <<<"$versions") == '["1.3.0"]' ]] \
  || fail "npm should see only the approved version, saw $versions"
echo "ok: npm sees only left-pad 1.3.0"

if npm install left-pad@1.2.0 --cache "$work/.npm-cache-gate" >"$work/install.log" 2>&1; then
  fail "an unapproved version installed"
fi
grep -q "ETARGET\|No matching version" "$work/install.log" || { cat "$work/install.log"; fail "unexpected error for an unapproved version"; }
echo "ok: npm can't resolve an unapproved version"

status=$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $pat" "$FLOCK/npm/left-pad/-/left-pad-1.2.0.tgz")
[[ $status == 403 ]] || fail "a direct download of an unapproved version should be 403, got $status"
echo "ok: a direct download of an unapproved version is refused (403)"

if npm install is-number --cache "$work/.npm-cache-gate" >"$work/install.log" 2>&1; then
  fail "a package with nothing approved installed"
fi
grep -q "404" "$work/install.log" || { cat "$work/install.log"; fail "unexpected error for a package not in the flock"; }
echo "ok: a package with nothing approved isn't in the flock (404)"

# 6. Revoking the token shuts the gate to it.
token_id=$(call "$dev" 200 GET /api/v1/tokens | jq -r '.[] | select(.name == "e2e laptop") | .id')
call "$dev" 204 DELETE "/api/v1/tokens/$token_id" >/dev/null
status=$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $pat" "$FLOCK/npm/left-pad")
[[ $status == 401 ]] || fail "a revoked token should get 401, got $status"
echo "ok: a revoked token is refused"

echo "sprint 3 request, review and install regression passed"
