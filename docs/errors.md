# flock error types

flock returns errors as [RFC 9457](https://www.rfc-editor.org/rfc/rfc9457) problem
details. The `type` links to an anchor on this page, and every response carries a
`traceId` to quote when you report a problem.

## catalogue.invalid-purl

The `purl` query parameter isn't a package URL with a version, such as
`pkg:npm/left-pad@1.3.0` or `pkg:nuget/Newtonsoft.Json@13.0.3`.

## identity.groups-overage

A warning on `GET /api/v1/me`, not an error. Microsoft Entra ID left the `groups` claim out of the
person's token because they belong to too many groups, so roles granted through groups couldn't
be applied. Grant flock roles as app roles instead. See [identity.md](identity.md).

## unexpected

flock hit an error it didn't expect. Nothing about the internals is returned.
Quote the `traceId` from the response when you raise an issue.
