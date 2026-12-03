# Building Java through flock (Maven and Gradle)

flock's gate is a Maven repository at `/maven/`, in the Maven 2 layout, so `mvn`, Gradle, sbt and IDEs
use it unchanged. Its `maven-metadata.xml` lists only approved versions that upstream still has;
everything else is invisible to the resolver, and a direct download of an unapproved version's file is
refused with the reason. Upstream is Maven Central by default.

flock names Maven artifacts as their package URL does: `group/artifact`, so slf4j-api 2.0.9 is
`pkg:maven/org.slf4j/slf4j-api@2.0.9`.

## Developers

Make a personal access token in flock (**Access tokens** in the web app). The username is ignored.

**Maven.** Make flock the mirror of every repository (`mirrorOf *`), so nothing reaches Central around
it, in `~/.m2/settings.xml`:

```xml
<settings>
  <mirrors>
    <mirror>
      <id>flock</id>
      <mirrorOf>*</mirrorOf>
      <url>https://flock.example.com/maven/</url>
    </mirror>
  </mirrors>
  <servers>
    <server>
      <id>flock</id>
      <username>me</username>
      <password>${env.FLOCK_TOKEN}</password>
    </server>
  </servers>
</settings>
```

**Gradle.** Replace `mavenCentral()` with flock, for plugins as well as dependencies, in
`settings.gradle(.kts)`:

```kotlin
pluginManagement {
    repositories {
        maven {
            url = uri("https://flock.example.com/maven/")
            credentials { username = "me"; password = providers.environmentVariable("FLOCK_TOKEN").get() }
        }
    }
}
dependencyResolutionManagement {
    repositoriesMode = RepositoriesMode.FAIL_ON_PROJECT_REPOS
    repositories {
        maven {
            url = uri("https://flock.example.com/maven/")
            credentials { username = "me"; password = providers.environmentVariable("FLOCK_TOKEN").get() }
        }
    }
}
```

mvn and Gradle send stored credentials only after the server asks, so flock answers an unauthenticated
request under `/maven/` with a `Basic` challenge alone (mvn gives up on one that offers `Bearer` first).
For CI, use a **team token** from the pipeline's secrets.

Name Maven plugins in full when you call them from the command line
(`mvn org.apache.maven.plugins:maven-dependency-plugin:3.8.1:tree`): flock serves each artifact's
metadata, not the group-level metadata that resolves a prefix such as `dependency:`. Plugins bound to
the build lifecycle, as most are, need nothing special.

## Asking for packages

A JVM build downloads more than its dependencies: plugins, their dependencies, parent poms and BOMs.
flock takes the whole set at once, from what one build against Central downloaded.

**Gradle.** Write Gradle's dependency verification file, which lists everything the build downloads,
plugins included, and send `gradle/verification-metadata.xml`:

```sh
gradle --write-verification-metadata sha256 build
```

Keep the file in the repository: Gradle then checks every file it downloads through flock against it
too. A `gradle.lockfile` (`gradle dependencies --write-locks`) also works, but lists dependencies only.

**Maven.** Maven has no lockfile, so build once with an empty local repository and send the list of
poms it downloaded:

```sh
mvn -Dmaven.repo.local=.flock-m2 verify
(cd .flock-m2 && find . -name '*.pom') > maven-inventory.txt
```

The output of `mvn dependency:tree -DoutputFile=tree.txt` also works and marks direct dependencies and
test scope, but it leaves out plugins and parent poms.

Send the file from **Requests** in the web app (choose **Maven**). Snapshots are skipped: they change
under the same version, so flock serves releases only.

## Hashes: flock hashes every file itself

A Maven version is several files (a pom, usually a jar, often a Gradle module, sometimes sources and
classifier jars), and Maven Central publishes only MD5 and SHA-1 checksums for most of them. So when a
version is asked for, flock:

1. reads the pom (its packaging says whether there's a jar, war, aar or nothing else) and, when the
   version has one, the Gradle module (`.module`), which lists every file of every variant;
2. downloads each of those files, hashing it as it streams (nothing is kept), and checks it against
   Central's `.sha1` file and, where the Gradle module records one, its SHA-256;
3. records a **file manifest** (each file's name, SHA-256 and SHA-1), and the version's hash is the
   SHA-256 of that manifest.

The reviewer sees the files in the request ("3 files, each hashed by flock…"). At approval flock keeps
the manifest beside the approved hash; every download is then verified against its own file's SHA-256,
and the gate refuses a manifest that no longer hashes to the approved value. Files that weren't in the
manifest, such as a `-sources.jar` of a version without a Gradle module, aren't served. flock writes
the `.sha1` and `.sha256` files clients ask for from the manifest, so a client's own check agrees with
the bytes flock verified; it doesn't serve `.md5`, `.sha512` or `.asc` files (clients treat them as
absent).

If Central's bytes disagree with its own checksums when the request is made, the request fails whole
(`502`). If they change after approval, the download is refused (`gateway.integrity-mismatch`).

**Lost sheep.** Central's version lists are sometimes incomplete, so an approved version missing from
`maven-metadata.xml` is only lost when its pom is gone too. Then it's marked missing upstream and the
gate stops serving it.

**The vet check** works as for the other ecosystems: OSV's Maven advisories (OSV names artifacts
`group:artifact`), the known-exploited and EPSS feeds, and lookalikes of popular artifacts, including a
popular artifact id under another group. **Build plugins** (`maven-plugin` packaging and Gradle plugin
markers) are called out for the reviewer: their code runs inside every build that uses them. A fix path
for a direct dependency suggests
`mvn versions:use-dep-version -Dincludes=group:artifact -DdepVersion=<fixed> -DforceVersion=true`.

## Configuration

```json
"Providers": {
  "maven": {
    "Upstream": "https://repo1.maven.org/maven2/",
    "Timeout": "00:01:00",
    "RetriesWhenThrottled": 3
  }
}
```

Central answers `429` when asked too fast; flock waits and asks again up to `RetriesWhenThrottled`
times. Any other upstream error is a `502`, never an allow. `deploy/e2e/maven-install.sh` proves it in CI
with the real `mvn` and `gradle` against Maven Central: both build through the gate with a fresh cache,
and neither can resolve a version nobody approved.
