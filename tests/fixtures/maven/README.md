# Maven upstream fixtures

Recorded from Maven Central (`https://repo1.maven.org/maven2/`) on 2026-12-03, in the repository's own
layout, so provider tests never touch the network. `RecordedUpstream.Maven()` serves every file here at
`/maven2/<path>`.

| Path | Recorded from |
| --- | --- |
| `org/slf4j/slf4j-api/maven-metadata.xml` | Trimmed to 1.7.36, 2.0.7, 2.0.8, 2.0.9, 2.0.16 and 2.1.0-alpha1 (upstream lists 109 versions) |
| `org/slf4j/slf4j-api/2.0.9/` | The pom (packaging `jar`, parent `slf4j-parent`), the jar and their `.sha1` files. No Gradle module, no `.sha256`: like most of Central |
| `org/slf4j/slf4j-parent/maven-metadata.xml` | Trimmed to 2.0.8, 2.0.9 and 2.0.16 |
| `org/slf4j/slf4j-parent/2.0.9/` | The pom (packaging `pom`) and its `.sha1` |
| `org/jspecify/jspecify/maven-metadata.xml` | As recorded: 0.2.0 to 1.0.1 |
| `org/jspecify/jspecify/1.0.0/` | The pom, the Gradle module (which lists the jar, sources and javadoc with their sha256), those three jars, and every file's `.sha1` |

`.asc`, `.md5`, `.sha256` and `.sha512` files weren't recorded: flock doesn't read them.
