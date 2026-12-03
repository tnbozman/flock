# flock error types

flock returns errors as [RFC 9457](https://www.rfc-editor.org/rfc/rfc9457) problem
details. The `type` links to an anchor on this page, and every response carries a
`traceId` to quote when you report a problem.

## catalogue.invalid-purl

The `purl` query parameter isn't a package URL with a version, such as
`pkg:npm/left-pad@1.3.0` or `pkg:nuget/Newtonsoft.Json@13.0.3`.

## gateway.not-in-flock

No approved version of the package (or of the version asked for) is in the flock, so flock
doesn't show it and doesn't ask the upstream registry about it. Ask for it in flock to have it
reviewed. Returned as 404 so package managers report "not found".

## gateway.not-approved

A direct download of a version that isn't approved. The detail says why: not in the flock yet,
quarantined until a risk assessment clears it, gone upstream, or rejected. Returned as 403.

## gateway.missing-upstream

The upstream registry no longer has an approved package or version: it was deleted or yanked.
flock keeps no copies, so it can't be served; it's a lost sheep and has to leave the flock.
flock raises `flock.gateway.upstream-missing.v1` so the teams using it can move off.

## gateway.upstream-unavailable

The upstream registry errored, timed out or answered with something flock couldn't read.
Nothing was served. flock has no cache to fall back on, by design. Returned as 502.

## gateway.integrity-mismatch

The bytes upstream don't match the hash recorded when the version was approved, which is how
tampering upstream shows up. Nothing was served: a small artifact gets this 502; a large one has
its connection cut before the last bytes, so the client never receives it whole. flock raises
`flock.gateway.integrity-mismatch.v1`.

## gateway.unsupported

Something flock's gate doesn't serve, such as search, audit or publishing, or a path the
ecosystem's protocol doesn't have.

## identity.groups-overage

A warning on `GET /api/v1/me`, not an error. Microsoft Entra ID left the `groups` claim out of the
person's token because they belong to too many groups, so roles granted through groups couldn't
be applied. Grant flock roles as app roles instead. See [identity.md](identity.md).

## unexpected

flock hit an error it didn't expect. Nothing about the internals is returned.
Quote the `traceId` from the response when you raise an issue.
