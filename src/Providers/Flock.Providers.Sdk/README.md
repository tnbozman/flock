# Flock.Providers.Sdk

Build a package ecosystem provider for [flock](https://github.com/tnbozman/flock), the
cache-less dependency gate.

A provider implements `IEcosystemProvider`: it parses the ecosystem's requests, fetches upstream
metadata and shows only approved versions whose upstream hash still matches, rewrites artifact
links to go through the gate, and opens upstream artifacts for streaming. It never decides what is
approved and never stores package bytes. flock's gate decides, and verifies every download against
the hash recorded at approval before the last byte leaves.

Upstream failures are `UpstreamException`s. The gate turns them into 502 (or 404 for a package
deleted upstream), never into an allow.

A provider must prove, with recorded upstream fixtures, that:

- an approved version is visible and downloads with a verified hash;
- an unapproved version is absent from metadata, and a direct download is denied with a reason;
- upstream errors surface as 502, never as an allow.

## Content-addressed ecosystems

Some ecosystems name what they serve by its digest, not by package and version: OCI registries,
where a manifest's or layer's digest is the address. A provider for one sets `UsesDistributionApi`
(the gate then speaks at `/v2/<ecosystem>/` and answers refusals with registry error codes) and
implements `OpenApprovedContentAsync`: given a `ContentRequest` and the approved versions of that
name, it answers `ApprovedContent` (the upstream artifact, the digest to verify it against, and the
approved version it belongs to) or `ContentRefused` with the reason. The gate still verifies every
byte, still decides nothing a provider says, and still stores nothing. Ecosystems served from paths
with a package and version in them, such as Maven repositories, keep to `OpenArtifactAsync`.

## Versions of many files without a strong upstream hash

Some registries publish a version as several files and offer only weak checksums for them: a Maven
artifact is a pom, a jar, perhaps a Gradle module and sources, usually with sha1 files beside them.
A provider for one hashes each file itself when it describes a version (`DescribeVersionsAsync`),
and returns the hashes as `VersionFacts.Files`, a `FileManifest`. The version is approved at the
manifest's `Digest` (the sha256 of its canonical text), and flock keeps the manifest's text with
the approval. The gate hands it back as `ApprovedVersion.Files`; read it with
`FileManifest.TryRead`, which refuses one that no longer hashes to the approved value, and verify
each download against `ExpectedFor(fileName)`. Files that aren't in the manifest aren't served.

## Comparing what changed inside a version

`OpenArchiveAsync(name, version, approved)` tells flock where a version's package archive is, its format
(`TarGzip` or `Zip`) and the hash to check it against: the approval's hash for an approved version, upstream's
otherwise. flock downloads it into memory, checks the hash before reading a byte of it, and compares file names,
sizes and indicators with another version ([docs/content-diff.md](../../../docs/content-diff.md)). Nothing is
stored. If upstream's hash for an approved version differs from the approval's, throw `UpstreamException.Mismatch`.

The default returns `null`: the ecosystem can't be compared. OCI images do this, since an image isn't one archive.
