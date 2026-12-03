#!/usr/bin/env bash
# Sprint 6's PyPI demo with the real pip, against the compose stack and the real Python Package
# Index (run after `docker compose up -d --build`): a developer asks for a hashed requirements.txt,
# a team lead approves it, and pip then downloads it through the gate with the developer's personal
# token as its password, every hash checked. A version nobody approved isn't there for pip to find.
set -euo pipefail

FLOCK=${FLOCK:-http://localhost:8080}
KEYCLOAK=${KEYCLOAK:-http://localhost:8081}
REALM="$KEYCLOAK/realms/flock"
PIP=${PIP:-python3 -m pip}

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
lead=$(person lead)

# six 1.17.0, as pip-compile --generate-hashes writes it: the wheel's and the sdist's sha256.
cat > "$work/requirements.txt" <<'REQ'
six==1.17.0 \
    --hash=sha256:4721f391ed90541fddacab5acf947aa0d3dc7d27b2e1e8eda2be8970586c3274 \
    --hash=sha256:ff70335d468e7eb6ec65b95b99d3a2836546063f63acc5171de367e834932a81
    # via -r requirements.in
REQ

# 1. A developer asks for it; a team lead approves the tree.
body=$(jq -n --rawfile lockfile "$work/requirements.txt" \
  '{ecosystem: "pypi", project: "data-jobs", justification: "e2e: sprint 6 demo", lockfile: $lockfile}')
id=$(call "$dev" 201 POST /api/v1/requests "$body" | jq -r .summary.id)
status=$(call "$dev" 200 GET "/api/v1/requests/$id" | jq -r .summary.status)
if [[ $status == Pending ]]; then
  call "$lead" 200 POST "/api/v1/review/$id/approve" '{"reason":"Small and stable."}' \
    | jq -e '.summary.status == "Approved"' >/dev/null || fail "the approval wasn't recorded"
fi
call "$dev" 200 GET "/api/v1/status?purl=pkg:pypi/six@1.17.0" | jq -e '.state == "Approved"' >/dev/null \
  || fail "six 1.17.0 isn't in the flock"
echo "ok: the requirements.txt was requested and approved"

# 2. pip, with a personal token as the password (the way pip and uv send credentials).
pat=$(call "$dev" 201 POST /api/v1/tokens '{"name":"e2e pip","days":1}' | jq -r .token)
host=${FLOCK#*://}
index="${FLOCK%%://*}://__token__:$pat@$host/pypi/simple/"

$PIP download --no-deps --require-hashes --only-binary=:all: --no-cache-dir --disable-pip-version-check \
  --index-url "$index" -r "$work/requirements.txt" -d "$work/wheels" >"$work/pip.log" 2>&1 \
  || { cat "$work/pip.log"; fail "pip couldn't download six 1.17.0 through the gate"; }
ls "$work/wheels"/six-1.17.0-*.whl >/dev/null || fail "pip didn't save the wheel"
echo "ok: pip downloaded six 1.17.0 through the gate, hashes checked"

# 3. A version nobody approved isn't in the index pip sees.
if $PIP download --no-deps --only-binary=:all: --no-cache-dir --disable-pip-version-check \
  --index-url "$index" six==1.16.0 -d "$work/unapproved" >"$work/pip-unapproved.log" 2>&1; then
  fail "pip downloaded six 1.16.0, which nobody approved"
fi
grep -q "No matching distribution" "$work/pip-unapproved.log" || { cat "$work/pip-unapproved.log"; fail "pip failed for another reason"; }
echo "ok: an unapproved version isn't there for pip"

# 4. Without a token the gate is shut.
code=$(curl -s -o /dev/null -w '%{http_code}' "$FLOCK/pypi/simple/six/")
[[ $code == 401 ]] || fail "the gate answered $code without a token"
echo "ok: no token, no index"
