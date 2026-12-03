#!/usr/bin/env bash
# Sprint 7's NuGet demo with the real dotnet CLI, against the compose stack and the real nuget.org
# (run after `docker compose up -d --build`): a developer asks for a packages.lock.json, a team lead
# approves it, and `dotnet restore` then restores it through the gate with the developer's personal
# token as its password, every package checked against the hash recorded at approval. A version
# nobody approved isn't there for dotnet to find, so restore fails and says so.
set -euo pipefail

FLOCK=${FLOCK:-http://localhost:8080}
KEYCLOAK=${KEYCLOAK:-http://localhost:8081}
REALM="$KEYCLOAK/realms/flock"
DOTNET=${DOTNET:-dotnet}
# Off where OSV can't be reached; then advisories come from a double that knows nothing about NuGet.
CHECK_OSV=${CHECK_OSV:-1}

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

# A project that needs Microsoft.Bcl.HashCode 6.0.0, and the lockfile dotnet restore writes for it.
project() { # project <dir> <version>
  mkdir -p "$1"
  cat > "$1/app.csproj" <<PROJ
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Microsoft.Bcl.HashCode" Version="$2" />
  </ItemGroup>
</Project>
PROJ
}
cat > "$work/packages.lock.json" <<'LOCK'
{
  "version": 1,
  "dependencies": {
    "net10.0": {
      "Microsoft.Bcl.HashCode": {
        "type": "Direct",
        "requested": "[6.0.0, )",
        "resolved": "6.0.0",
        "contentHash": "GI4jcoi6eC9ZhNOQylIBaWOQjyGaR8T6N3tC1u8p3EXfndLCVNNWa+Zp+ocjvvS3kNBN09Zma2HXL0ezO0dRfw=="
      }
    }
  }
}
LOCK

# 1. A developer asks for it; a team lead approves the tree.
body=$(jq -n --rawfile lockfile "$work/packages.lock.json" \
  '{ecosystem: "nuget", project: "billing-api", justification: "e2e: sprint 7 demo", lockfile: $lockfile}')
id=$(call "$dev" 201 POST /api/v1/requests "$body" | jq -r .summary.id)
status=$(call "$dev" 200 GET "/api/v1/requests/$id" | jq -r .summary.status)
if [[ $status == Pending ]]; then
  call "$lead" 200 POST "/api/v1/review/$id/approve" '{"reason":"Microsoft, MIT, no build hooks."}' \
    | jq -e '.summary.status == "Approved"' >/dev/null || fail "the approval wasn't recorded"
fi
call "$dev" 200 GET "/api/v1/status?purl=pkg:nuget/microsoft.bcl.hashcode@6.0.0" | jq -e '.state == "Approved"' >/dev/null \
  || fail "Microsoft.Bcl.HashCode 6.0.0 isn't in the flock"
echo "ok: the packages.lock.json was requested and approved"

# 2. dotnet restore, with a personal token as the password in nuget.config.
pat=$(call "$dev" 201 POST /api/v1/tokens '{"name":"e2e dotnet","days":1}' | jq -r .token)
cat > "$work/nuget.config" <<CONFIG
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="flock" value="$FLOCK/nuget/v3/index.json" allowInsecureConnections="true" />
  </packageSources>
  <packageSourceCredentials>
    <flock>
      <add key="Username" value="dev" />
      <add key="ClearTextPassword" value="$pat" />
    </flock>
  </packageSourceCredentials>
</configuration>
CONFIG

restore() { # restore <dir> <log>
  DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 NUGET_PACKAGES="$work/packages-$(basename "$1")" \
    $DOTNET restore "$1/app.csproj" --configfile "$work/nuget.config" --no-http-cache >"$2" 2>&1
}

project "$work/approved" 6.0.0
restore "$work/approved" "$work/restore.log" || { cat "$work/restore.log"; fail "dotnet restore couldn't restore Microsoft.Bcl.HashCode 6.0.0 through the gate"; }
ls "$work/packages-approved/microsoft.bcl.hashcode/6.0.0/microsoft.bcl.hashcode.6.0.0.nupkg" >/dev/null || fail "dotnet didn't save the package"
echo "ok: dotnet restore restored Microsoft.Bcl.HashCode 6.0.0 through the gate, hash checked"

# 3. A version nobody approved isn't in the feed dotnet sees.
project "$work/unapproved" "[1.1.1]"
if restore "$work/unapproved" "$work/restore-unapproved.log"; then
  fail "dotnet restored Microsoft.Bcl.HashCode 1.1.1, which nobody approved"
fi
grep -q "NU1102\|NU1101\|NU1103" "$work/restore-unapproved.log" || { cat "$work/restore-unapproved.log"; fail "dotnet restore failed for another reason"; }
echo "ok: an unapproved version isn't there for dotnet ($(grep -m1 -o 'NU110[0-9]: [^[]*' "$work/restore-unapproved.log"))"

# 4. Without a token the gate is shut.
code=$(curl -s -o /dev/null -w '%{http_code}' "$FLOCK/nuget/v3/index.json")
[[ $code == 401 ]] || fail "the gate answered $code without a token"
echo "ok: no token, no feed"

# 5. The vet check finds NuGet advisories in OSV: Newtonsoft.Json 10.0.3 has GHSA-5crp-9r3c-p9vr
#    (fixed in 13.0.1). flock keeps NuGet ids in lower case, so this proves OSV matches them.
if [[ $CHECK_OSV == 1 ]]; then
  lock=$(jq -n '{version: 1, dependencies: {"net10.0": {"Newtonsoft.Json": {type: "Direct", requested: "[10.0.3, )", resolved: "10.0.3", contentHash: "x"}}}}')
  body=$(jq -n --arg lockfile "$lock" '{ecosystem: "nuget", project: "legacy-api", justification: "e2e: advisories for NuGet", lockfile: $lockfile}')
  id=$(call "$dev" 201 POST /api/v1/requests "$body" | jq -r .summary.id)
  call "$dev" 200 GET "/api/v1/requests/$id" \
    | jq -e '[.items[] | select(.name == "newtonsoft.json") | .evidence.advisories[]?.id] | any(. == "GHSA-5crp-9r3c-p9vr")' >/dev/null \
    || { cat "$work/body"; echo; fail "OSV's advisory for Newtonsoft.Json 10.0.3 wasn't found"; }
  echo "ok: the vet check found GHSA-5crp-9r3c-p9vr for Newtonsoft.Json 10.0.3"
fi
