#!/usr/bin/env bash
# Installs packages with the real npm client through flock's gate, against the compose stack.
# Run after `docker compose up -d --build`. Used by CI as the sprint 2 regression test.
set -euo pipefail

FLOCK=${FLOCK:-http://localhost:8080}
KEYCLOAK=${KEYCLOAK:-http://localhost:8081}
LEFT_PAD_130=sha512-XI5MPzVNApjAyhQzphX8BkmKsKUxD4LdyK24iZeQGinBN9yTQT3bFlCBy/aVx2HrNcqQGsdot8ghrjyrvMCoEA==

for _ in $(seq 1 90); do curl -fsS -o /dev/null "$FLOCK/health/ready" && break; sleep 2; done

# A CI pipeline signs in as itself (client credentials), not as a person.
token=$(curl -fsS "$KEYCLOAK/realms/flock/protocol/openid-connect/token" \
  -d grant_type=client_credentials -d client_id=flock-ci -d client_secret=flock-ci-secret | jq -r .access_token)

# Stands in for a reviewer approving left-pad 1.3.0 in flock (the review screens arrive in sprint 3).
docker compose exec -T postgres psql -U flock -d flock -v ON_ERROR_STOP=1 -c \
  "INSERT INTO catalogue.package_versions (\"Id\", \"Ecosystem\", \"Name\", \"Version\", \"State\", \"Reason\", \"Integrity\", \"UpdatedAt\")
   VALUES (gen_random_uuid(), 'npm', 'left-pad', '1.3.0', 'Approved', 'Approved for the e2e test', '$LEFT_PAD_130', now())
   ON CONFLICT DO NOTHING;"

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cd "$work"
host=${FLOCK#http://}
cat > .npmrc <<NPMRC
registry=$FLOCK/npm/
//$host/npm/:_authToken=$token
audit=false
fund=false
update-notifier=false
NPMRC
echo '{"name":"flock-e2e","version":"1.0.0","private":true}' > package.json

fail() { echo "FAIL: $*"; exit 1; }

versions=$(npm view left-pad versions --json)
[[ $(jq -c . <<<"$versions") == '"1.3.0"' || $(jq -c . <<<"$versions") == '["1.3.0"]' ]] \
  || fail "npm should see only the approved version, saw $versions"
echo "ok: npm sees only left-pad 1.3.0"

npm install left-pad@1.3.0 --cache "$work/.npm-cache" >/dev/null || fail "installing the approved version failed"
[[ $(jq -r .version node_modules/left-pad/package.json) == 1.3.0 ]] || fail "left-pad 1.3.0 wasn't installed"
echo "ok: npm installs the approved version, hash verified by flock and npm"

if npm install left-pad@1.2.0 --cache "$work/.npm-cache" >install.log 2>&1; then
  fail "an unapproved version installed"
fi
grep -q "ETARGET\|No matching version" install.log || { cat install.log; fail "unexpected error for an unapproved version"; }
echo "ok: npm can't resolve an unapproved version"

status=$(curl -s -o /dev/null -w '%{http_code}' -H "Authorization: Bearer $token" "$FLOCK/npm/left-pad/-/left-pad-1.2.0.tgz")
[[ $status == 403 ]] || fail "a direct download of an unapproved version should be 403, got $status"
echo "ok: a direct download of an unapproved version is refused (403)"

if npm install is-number --cache "$work/.npm-cache" >install.log 2>&1; then
  fail "a package with nothing approved installed"
fi
grep -q "404" install.log || { cat install.log; fail "unexpected error for a package not in the flock"; }
echo "ok: a package with nothing approved isn't in the flock (404)"

echo "npm install regression passed"
