#!/usr/bin/env bash
# Sets the scene for the load test against the e2e stack (compose.yaml + compose.e2e.yaml): publishes a
# package to the upstream double, has a developer ask for it and a team lead approve it, and makes a
# personal token. Prints the k6 environment (FLOCK_URL, TOKEN, PACKAGE, VERSION, TARBALL, DENIED_TARBALL).
set -euo pipefail

FLOCK=${FLOCK:-http://localhost:8080}
KEYCLOAK=${KEYCLOAK:-http://localhost:8081}
UPSTREAM=${UPSTREAM:-http://localhost:4873}
REALM="$KEYCLOAK/realms/flock"

for _ in $(seq 1 90); do curl -fsS -o /dev/null "$FLOCK/health/ready" && break; sleep 2; done

person() {
  curl -fsS "$REALM/protocol/openid-connect/token" \
    -d grant_type=password -d client_id=flock-web -d scope=openid \
    -d username="$1" -d password="$1" | jq -r .access_token
}

name="flock-load-$(date +%s)"
published=$(curl -fsS -X POST "$UPSTREAM/_e2e/packages" -H 'Content-Type: application/json' \
  --data-binary "{\"name\":\"$name\",\"versions\":[{\"version\":\"1.0.0\"},{\"version\":\"2.0.0\"}]}")
integrity=$(jq -r '.versions["1.0.0"].integrity' <<<"$published")
resolved=$(jq -r '.versions["1.0.0"].resolved' <<<"$published")

lockfile=$(jq -n --arg name "$name" --arg integrity "$integrity" --arg resolved "$resolved" \
  '{name: "load", version: "1.0.0", lockfileVersion: 3, requires: true, packages: {"": {name: "load", version: "1.0.0", dependencies: {($name): "1.0.0"}}, ("node_modules/" + $name): {version: "1.0.0", resolved: $resolved, integrity: $integrity, license: "MIT"}}}')
dev=$(person dev)
lead=$(person lead)
id=$(curl -fsS -X POST "$FLOCK/api/v1/requests" -H "Authorization: Bearer $dev" -H 'Content-Type: application/json' \
  --data-binary "$(jq -n --arg lockfile "$lockfile" '{ecosystem: "npm", project: "load-test", justification: "Load test", lockfile: $lockfile}')" | jq -r .summary.id)
curl -fsS -o /dev/null -X POST "$FLOCK/api/v1/review/$id/approve" -H "Authorization: Bearer $lead" -H 'Content-Type: application/json' -d '{"reason":"Load test"}'
token=$(curl -fsS -X POST "$FLOCK/api/v1/tokens" -H "Authorization: Bearer $dev" -H 'Content-Type: application/json' -d '{"name":"load test","days":1}' | jq -r .token)

echo "FLOCK_URL=$FLOCK"
echo "TOKEN=$token"
echo "PACKAGE=$name"
echo "VERSION=1.0.0"
echo "TARBALL=/npm/$name/-/$name-1.0.0.tgz"
echo "DENIED_TARBALL=/npm/$name/-/$name-2.0.0.tgz"
