#!/usr/bin/env bash
# Sprint 9's Java demo with the real mvn and gradle, against the compose stack and the real Maven Central
# (run after `docker compose up -d --build`). For each tool: a developer builds once against Central and
# asks flock for everything that build downloaded (for Maven, the poms in a fresh local repository; for
# Gradle, gradle/verification-metadata.xml). flock hashes every file itself and checks Central's checksums;
# a team lead approves; the same build then runs with a fresh cache through the gate, a Maven mirror
# (mirrorOf *) or a Gradle repository, with the developer's personal token as its password, every file
# checked against the hash recorded at approval. A version nobody approved isn't there to resolve.
set -euo pipefail

FLOCK=${FLOCK:-http://localhost:8080}
KEYCLOAK=${KEYCLOAK:-http://localhost:8081}
REALM="$KEYCLOAK/realms/flock"
MVN=${MVN:-mvn}
GRADLE=${GRADLE:-gradle}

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
cyber=$(person cyber)
pat=$(call "$dev" 201 POST /api/v1/tokens '{"name":"e2e mvn and gradle","days":1}' | jq -r .token)

# ask <file> <project>: a developer asks for what a build downloaded; a cyber lead assesses anything red
# (Central's real advisories change over time) and a team lead approves the tree.
ask() {
  local body id status
  body=$(jq -n --rawfile lockfile "$1" --arg project "$2" \
    '{ecosystem: "maven", project: $project, justification: "e2e: sprint 9 demo", lockfile: $lockfile}')
  id=$(call "$dev" 201 POST /api/v1/requests "$body" | jq -r .summary.id)
  call "$dev" 200 GET "/api/v1/requests/$id" > "$work/request.json"
  jq -e '[.items[] | select(.verdict == "New") | .files] | all(. != null)' "$work/request.json" >/dev/null \
    || fail "a new Maven version has no file manifest"
  for purl in $(jq -r '.items[] | select(.evidence.tier == "Red") | .purl' "$work/request.json"); do
    if jq -e --arg p "$purl" '.items[] | select(.purl == $p) | .evidence.advisories[] | select(.malicious)' "$work/request.json" >/dev/null; then
      fail "$purl is reported as malicious"
    fi
    call "$cyber" 201 POST /api/v1/assessments "$(jq -n --arg purl "$purl" '{purl: $purl, rationale: "e2e: build tooling only, sprint 9 demo", days: 1}')" >/dev/null
    echo "    assessed $purl (red on today's advisories)"
  done
  status=$(call "$dev" 200 GET "/api/v1/requests/$id" | jq -r .summary.status)
  if [[ $status == Pending ]]; then
    call "$lead" 200 POST "/api/v1/review/$id/approve" '{"reason":"e2e: what the build downloaded from Central."}' \
      | jq -e '.summary.status == "Approved"' >/dev/null || fail "the approval of $2 wasn't recorded"
  fi
  echo "ok: $(jq '.items | length' "$work/request.json") versions asked for by $2, hashed file by file and approved"
}

# Behind an HTTPS proxy (as in some sandboxes), Maven needs it in settings.xml; CI has none.
proxy_xml=""
if [[ -n ${HTTPS_PROXY:-${https_proxy:-}} ]]; then
  hostport=${HTTPS_PROXY:-$https_proxy}; hostport=${hostport#*://}; hostport=${hostport%/}
  proxy_xml="<proxies><proxy><id>egress</id><active>true</active><protocol>https</protocol><host>${hostport%:*}</host><port>${hostport##*:}</port><nonProxyHosts>localhost|127.0.0.1</nonProxyHosts></proxy></proxies>"
fi
echo "<settings>$proxy_xml</settings>" > "$work/central.xml"
cat > "$work/flock.xml" <<SETTINGS
<settings>
  $proxy_xml
  <mirrors>
    <mirror><id>flock</id><mirrorOf>*</mirrorOf><url>$FLOCK/maven/</url></mirror>
  </mirrors>
  <servers>
    <server><id>flock</id><username>dev</username><password>$pat</password></server>
  </servers>
</settings>
SETTINGS

# ---- Maven ----
maven_project() { # maven_project <dir> <slf4j version>
  mkdir -p "$1/src/main/java/billing"
  cat > "$1/pom.xml" <<POM
<project xmlns="http://maven.apache.org/POM/4.0.0">
  <modelVersion>4.0.0</modelVersion>
  <groupId>com.example</groupId>
  <artifactId>billing</artifactId>
  <version>1.0.0</version>
  <properties>
    <maven.compiler.release>17</maven.compiler.release>
    <project.build.sourceEncoding>UTF-8</project.build.sourceEncoding>
  </properties>
  <dependencies>
    <dependency><groupId>org.slf4j</groupId><artifactId>slf4j-api</artifactId><version>$2</version></dependency>
  </dependencies>
</project>
POM
  cat > "$1/src/main/java/billing/Receipts.java" <<'JAVA'
package billing;

import org.slf4j.Logger;
import org.slf4j.LoggerFactory;

public final class Receipts {
    private static final Logger LOG = LoggerFactory.getLogger(Receipts.class);

    public static void main(String[] args) {
        LOG.info("receipts");
    }
}
JAVA
}

mvn_compile() { # mvn_compile <dir> <settings> <local repository> <log>
  (cd "$1" && $MVN -B -ntp -s "$2" -Dmaven.repo.local="$3" compile) >"$4" 2>&1
}

maven_project "$work/maven" 2.0.9
mvn_compile "$work/maven" "$work/central.xml" "$work/m2-central" "$work/mvn-central.log" || { tail -40 "$work/mvn-central.log"; fail "mvn couldn't build against Central"; }
(cd "$work/m2-central" && find . -name '*.pom' | sort) > "$work/maven-inventory.txt"
echo "ok: mvn compile against Central downloaded $(wc -l < "$work/maven-inventory.txt") poms' worth of versions"
ask "$work/maven-inventory.txt" billing-maven

rm -rf "$work/maven/target"
mvn_compile "$work/maven" "$work/flock.xml" "$work/m2-flock" "$work/mvn-flock.log" || { tail -40 "$work/mvn-flock.log"; fail "mvn couldn't build through the gate"; }
ls "$work/m2-flock/org/slf4j/slf4j-api/2.0.9/slf4j-api-2.0.9.jar" >/dev/null || fail "mvn didn't save slf4j-api through the gate"
echo "ok: mvn compile built through the gate (mirrorOf *), every file checked against its approved hash"

maven_project "$work/maven-unapproved" 2.0.16
if mvn_compile "$work/maven-unapproved" "$work/flock.xml" "$work/m2-unapproved" "$work/mvn-unapproved.log"; then
  fail "mvn resolved slf4j-api 2.0.16, which nobody approved"
fi
grep -q "slf4j-api" "$work/mvn-unapproved.log" || { tail -30 "$work/mvn-unapproved.log"; fail "mvn failed for another reason"; }
echo "ok: an unapproved version isn't there for mvn ($(grep -m1 -o 'Could not [a-z]* artifact org.slf4j:slf4j-api[^ ]*\|status code: 40[34][^,]*' "$work/mvn-unapproved.log" || echo 'not found'))"

# ---- Gradle ----
gradle_project() { # gradle_project <dir> <jspecify version>
  mkdir -p "$1"
  echo "rootProject.name = 'billing-gradle'" > "$1/settings.gradle"
  cat > "$1/build.gradle" <<GRADLE
plugins { id 'java' }

repositories {
    maven {
        url = uri(providers.environmentVariable('FLOCK_MAVEN').getOrElse('https://repo1.maven.org/maven2/'))
        allowInsecureProtocol = true
        if (providers.environmentVariable('FLOCK_TOKEN').isPresent()) {
            credentials {
                username = 'dev'
                password = providers.environmentVariable('FLOCK_TOKEN').get()
            }
        }
    }
}

dependencies {
    implementation 'org.jspecify:jspecify:$2'
    implementation 'org.slf4j:slf4j-api:2.0.9'
}

tasks.register('copyDependencies', Copy) {
    from configurations.runtimeClasspath
    into layout.buildDirectory.dir('dependencies')
}
GRADLE
}

gradle_run() { # gradle_run <dir> <gradle user home> <log> [args...]
  local dir=$1 home=$2 log=$3; shift 3
  (cd "$dir" && GRADLE_USER_HOME="$home" $GRADLE --no-daemon --console=plain -q "$@") >"$log" 2>&1
}

gradle_project "$work/gradle" 1.0.0
gradle_run "$work/gradle" "$work/gradle-central" "$work/gradle-central.log" --write-verification-metadata sha256 copyDependencies \
  || { tail -40 "$work/gradle-central.log"; fail "gradle couldn't build against Central"; }
ask "$work/gradle/gradle/verification-metadata.xml" billing-gradle

# Gradle still checks its own verification-metadata.xml, so every file is checked twice: by flock and by Gradle.
rm -rf "$work/gradle/build"
FLOCK_MAVEN="$FLOCK/maven/" FLOCK_TOKEN="$pat" gradle_run "$work/gradle" "$work/gradle-flock" "$work/gradle-flock.log" copyDependencies \
  || { tail -40 "$work/gradle-flock.log"; fail "gradle couldn't resolve through the gate"; }
ls "$work/gradle/build/dependencies/jspecify-1.0.0.jar" >/dev/null || fail "gradle didn't copy jspecify through the gate"
echo "ok: gradle resolved jspecify (Gradle module, jar) and slf4j-api through the gate, verified by flock and by Gradle"

gradle_project "$work/gradle-unapproved" 1.0.1
if FLOCK_MAVEN="$FLOCK/maven/" FLOCK_TOKEN="$pat" gradle_run "$work/gradle-unapproved" "$work/gradle-unapproved-home" "$work/gradle-unapproved.log" copyDependencies; then
  fail "gradle resolved jspecify 1.0.1, which nobody approved"
fi
grep -q "jspecify" "$work/gradle-unapproved.log" || { tail -30 "$work/gradle-unapproved.log"; fail "gradle failed for another reason"; }
echo "ok: an unapproved version isn't there for gradle"

# ---- Without a token the gate is shut ----
code=$(curl -s -o /dev/null -w '%{http_code}' "$FLOCK/maven/org/slf4j/slf4j-api/maven-metadata.xml")
[[ $code == 401 ]] || fail "the gate answered $code without a token"
echo "ok: no token, no repository"
