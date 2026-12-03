#!/usr/bin/env bash
# Sprint 8's demo with the real docker, against the compose stack, Docker Hub and the real Trivy in
# the flock image (run after `docker compose up -d --build`): a developer asks for hello-world pinned
# by digest, Trivy scans it, a team lead approves it, and `docker pull` then works through flock with
# the developer's personal token as the password. An image nobody approved fails to pull.
set -euo pipefail

FLOCK=${FLOCK:-http://localhost:8080}
KEYCLOAK=${KEYCLOAK:-http://localhost:8081}
REALM="$KEYCLOAK/realms/flock"
# docker treats localhost registries as plain HTTP, so no TLS is needed for the demo.
REGISTRY=${REGISTRY:-localhost:8080}
# hello-world's multi-platform index, as recorded in tests/fixtures/oci.
DIGEST=sha256:1e4c05b897a751332ce85c7e9449da2d93514ea2dea6dbb0e2753c9e949b2bfa
IMAGE=docker.io/library/hello-world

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
export DOCKER_CONFIG="$work/docker"
trap 'rm -rf "$work"; docker image rm -f "$REGISTRY/oci/$IMAGE@$DIGEST" >/dev/null 2>&1 || true' EXIT

dev=$(person dev)
lead=$(person lead)

# 1. A developer asks for the image as a Dockerfile pins it; Trivy scans it; a team lead approves.
printf 'FROM %s@%s\n' "$IMAGE" "$DIGEST" > "$work/Dockerfile"
body=$(jq -n --rawfile lockfile "$work/Dockerfile" \
  '{ecosystem: "oci", project: "hello-service", justification: "e2e: sprint 8 demo", lockfile: $lockfile}')
id=$(call "$dev" 201 POST /api/v1/requests "$body" | jq -r .summary.id)
status=$(call "$dev" 200 GET "/api/v1/requests/$id" | jq -r .summary.status)
if [[ $status == Pending ]]; then
  call "$lead" 200 POST "/api/v1/review/$id/approve" '{"reason":"The smallest image there is."}' \
    | jq -e '.summary.status == "Approved"' >/dev/null || fail "the approval wasn't recorded"
fi
call "$dev" 200 GET "/api/v1/status?purl=pkg:oci/$IMAGE@$DIGEST" | jq -e '.state == "Approved"' >/dev/null \
  || fail "hello-world isn't in the flock"
echo "ok: hello-world was requested, scanned by Trivy and approved"

# 2. docker login with a personal token as the password, then docker pull by digest.
pat=$(call "$dev" 201 POST /api/v1/tokens '{"name":"e2e docker","days":1}' | jq -r .token)
echo "$pat" | docker login "$REGISTRY" --username dev --password-stdin >/dev/null || fail "docker login was refused"
docker pull "$REGISTRY/oci/$IMAGE@$DIGEST" >"$work/pull.log" 2>&1 \
  || { cat "$work/pull.log"; fail "docker couldn't pull the approved digest through flock"; }
grep -q "$DIGEST" "$work/pull.log" || { cat "$work/pull.log"; fail "docker pulled something else"; }
echo "ok: docker pulled hello-world@$DIGEST through flock, every manifest and layer checked"

# 3. An image nobody approved fails to pull, with flock's reason.
if docker pull "$REGISTRY/oci/docker.io/library/busybox:1.37" >"$work/denied.log" 2>&1; then
  fail "docker pulled busybox, which nobody approved"
fi
# docker resolves a tag with HEAD, which has no body, so it can only say "not found". The reason is in
# the registry error a GET of the same manifest answers with.
grep -qiE "not found|denied|in the flock" "$work/denied.log" || { cat "$work/denied.log"; fail "docker failed for another reason"; }
reason=$(curl -sS -u "dev:$pat" -H 'Accept: application/vnd.oci.image.index.v1+json' \
  "$FLOCK/v2/oci/docker.io/library/busybox/manifests/1.37" | jq -r '.errors[0].code + ": " + .errors[0].message')
[[ $reason == NAME_UNKNOWN:*"in the flock"* ]] || fail "the registry gave no reason: $reason"
echo "ok: an unapproved image doesn't pull ($(tail -1 "$work/denied.log")), and the registry says why: $reason"

# 4. Without a login the registry is shut.
docker logout "$REGISTRY" >/dev/null
docker image rm -f "$REGISTRY/oci/$IMAGE@$DIGEST" >/dev/null 2>&1 || true
if docker pull "$REGISTRY/oci/$IMAGE@$DIGEST" >"$work/anonymous.log" 2>&1; then
  fail "docker pulled without signing in"
fi
echo "ok: no login, no pull"
