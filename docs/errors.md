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
flock raises `flock.gateway.upstream-missing.v1`, marks it `MissingUpstream`, and notifies the people
who asked for it and the team leads so they can move off. The nightly head count finds lost sheep
before anyone tries to install them.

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

## catalogue.missing-hash

A version can't be approved without the hash upstream serves for it, because the gate verifies
every download against that hash. Internal: Review reports it when a tree's hashes can't be read.

## catalogue.hash-conflict

The version is already approved at a different hash. An approved hash is never replaced: if
upstream now serves different bytes, that's an integrity problem to investigate, not a new
approval. Returned as 409.

## catalogue.needs-vet-check

The version is quarantined or missing upstream. Approving a request can't release it; only a
risk assessment (a vet check, sprint 4) can. Returned as 409.

## intake.invalid-request

The request is missing its project, justification or lockfile, or the lockfile pins no
registry packages. Returned as 400.

## intake.invalid-lockfile

flock couldn't read the lockfile. For npm, use a `package-lock.json` from npm 7 or later
(lockfile version 2 or 3). The detail says what was wrong. Returned as 400.

## intake.unknown-ecosystem

No provider serves that ecosystem. Today flock serves `npm`. Returned as 400.

## intake.upstream-unavailable

flock checks every new version's hash upstream when a request arrives, and its advisories in OSV,
CISA KEV and FIRST EPSS, and one of them couldn't be reached. Nothing was saved; send the request
again later. No answer is never read as "no advisories". Returned as 502.

## intake.not-found

There's no request with that id. Returned as 404.

## intake.not-pending

The request has already been decided. Internal: Review reports it as `review.not-pending`.

## identity.team-not-found

There's no team with that id. Teams come from your identity provider ([provisioning.md](provisioning.md)).
Returned as 404.

## identity.not-in-team

Only the team's own people (and admins) can see or manage its tokens. Returned as 403.

## intake.team-required

You're in more than one team, so say which one the request is for (`teamId`). Its team leads decide
it. Returned as 400.

## intake.not-in-team

A request can only be for a team you're in. Returned as 400.

## review.not-your-team

The request is for a team you're not in; that team's leads decide it. Requests with no team can be
decided by any team lead. Returned as 403.

## review.not-found

There's no request with that id. Returned as 404.

## review.not-pending

The request has already been approved or rejected, perhaps by another reviewer a moment ago.
Returned as 409.

## review.own-request

Reviewers can't decide on requests they made themselves (four eyes). Another reviewer has to.
An installation can allow it with `Review:AllowSelfApproval=true`. Returned as 403.

## review.tree-blocked

The tree holds a version that can't join the flock as it is: quarantined, missing upstream, or
served upstream with different bytes from the lockfile's. Reject it with a way forward, or ask
for a vet check. Returned as 409.

## review.reason-required

A rejection needs a reason, because it's shown to everyone who tries to install the version.
Returned as 400.

## review.invalid-alternative

An alternative is a package URL with a version, such as
`pkg:npm/dayjs@1.11.13`. Returned as 400.

## gateway.unknown-ecosystem and gateway.invalid-lockfile

Internal answers from the Gateway to Intake, reported to callers as `intake.unknown-ecosystem`
and `intake.invalid-lockfile`.

## identity.invalid-token-request

A personal access token needs a name of up to 100 characters and lasts 1 to 90 days.
Returned as 400.

## identity.token-from-token

A personal access token can't make more tokens. Sign in to flock to make one. Returned as 403.

## review.needs-assessment

The tree has a red version: a severe advisory (malware, known exploited, high or critical, or an
EPSS of 10% or more) that no cyber lead has accepted. Nobody can approve it until a cyber lead
records a risk assessment, which releases the tree on its own when nothing else needs a decision.
Returned as 409.

## review.not-green

Internal: Review was asked to approve a tree by policy, and the tree isn't pending, green and
unblocked, or `Review:AutoApproveGreen` is off. A team lead decides it instead.

## advisories.unavailable

OSV, the CISA KEV catalog or FIRST EPSS couldn't be reached or answered with something flock
couldn't read, so flock can't say the version is safe. Nothing was decided. Returned as 502.

## advisories.invalid-purl

The `purl` isn't a package URL with a version, such as `pkg:npm/left-pad@1.1.3`. Returned as 400.

## advisories.invalid-assessment

A risk assessment needs a rationale of 20 to 4,000 characters and lasts from 1 to
`Advisories:MaxAssessmentDays` days (180 by default). Returned as 400.

## advisories.unknown-advisory

The assessment names an advisory that doesn't affect that version now. Assess the advisories
flock shows for it. Returned as 400.

## advisories.nothing-to-assess

No advisory affects the version, so there's no risk to accept. Returned as 409.

## advisories.malware

The version is reported as malware (an OSV `MAL-` report). Malware is never risk-accepted, by
anyone; use another package. Returned as 409.

## notifications.invalid-request

Marking notifications read needs up to 500 ids, or `"all": true`. Returned as 400.

## insights.invalid-window

The dashboard's `days`, or a replayed rule's `days`, isn't between 1 and 365. Returned as 400.

## insights.invalid-rule

A rule to replay names no tiers to auto-approve, or a tier that isn't green, amber or red.
Returned as 400.

## assurance.group-not-found

No group has that key ([evidence.md](evidence.md#groups-applications-and-portfolios)). Also returned by
Insights and the evidence API when asked to scope by an unknown group. Returned as 404.

## assurance.group-exists

A group already has that key. Keys are set once and never reused while the group exists. Returned as 409.

## assurance.invalid-group

The group isn't valid: a key that isn't 1 to 64 letters, digits, `.`, `_` or `-`; no name; a kind other
than application or portfolio; a criticality other than low, medium, high or critical; a parent that isn't
a portfolio; an owning team flock doesn't know; or projects or repositories on a portfolio. Returned as 400.

## assurance.group-cycle

Putting the portfolio there would put it inside itself. Returned as 400.

## assurance.group-not-empty

Applications or portfolios still sit inside it. Move or delete them first. Returned as 409.

## assurance.group-forbidden

Only admins create and delete groups, or change an application's kind, portfolio or owner. A team lead
changes the rest of their own team's application. Returned as 403.

## assurance.invalid-date

The date isn't a UTC day written `yyyy-MM-dd`, is in the future, or is past the retention period; or a
list's `from` is after its `to`, or they're more than 400 days apart. Returned as 400.

## assurance.day-not-sealed

The day isn't sealed: it isn't over yet, it's past the retention period, or flock has no signing key
([evidence.md](evidence.md#the-signing-key)). Its checks can still be read unsealed. Returned as 404.

## assurance.not-an-application

The group is a portfolio. Releases, SBOMs and patch status belong to its applications. Returned as 400.

## assurance.sbom-invalid

The SBOM can't be used: it isn't CycloneDX JSON 1.4 to 1.6, it lists no component with a versioned package URL,
it's larger than `Assurance:Products:MaxSbomBytes` (413) or lists more than `MaxComponents`; or the version is
missing (give `version`, or the SBOM's `metadata.component.version`), or the environment isn't one the
application deploys to. Returned as 400.

## assurance.sbom-forbidden

The sender may not record this application's releases: a CI job whose repository the application doesn't list,
or a team lead of another team. An admin or the owning team's lead adds the repository to the application.
Returned as 403.

## assurance.release-not-found

The application has no kept release with that version (flock keeps the current and previous release per
environment). Returned as 404.

## assurance.advisories-unavailable

The advisory feeds didn't answer, so an application's exposure can't be worked out. No answer is never "no
vulnerabilities"; try again once the feeds answer. Returned as 503.

## identity.invalid-agent-scope

An agent token asked for a scope flock doesn't have. The scopes are `read` (always granted), `request` and
`note`; there is no scope that approves, rejects or assesses. Returned as 400.

## identity.agent-scope-not-held

An agent token asked for a scope its maker doesn't hold: `request` needs someone who may request packages,
`note` someone who may add notes (developers, team leads and cyber leads). An agent can never do more than the
person behind it. Returned as 403.

## identity.agent-token-needs-team-lead

Only a team's lead may make an agent token for the team. Team members can still make the team's ordinary
tokens. Returned as 403.

## agents.invalid-note

A note must be about exactly one thing (a request or a package version with its version), have 1 to 4,000
characters of text, cite at most 10 evidence ids of at most 200 characters each with no spaces, and use an
idempotency key of at most 200 characters. Returned as 400.

## agents.unknown-request

The note names a request flock doesn't have. Returned as 404.

## agents.invalid-draft

A draft risk assessment on a note must be about a package version, name 1 to 10 advisories that affect that
version now (none reporting malware), last 1 to `Advisories:MaxAssessmentDays` days, and give a rationale long
enough for an assessment (20 to 4,000 characters). A draft accepts nothing. Returned as 400.

## advisories.unknown-draft

The assessment names a `draftNoteId` that isn't a draft for that version. Record it without the draft, or pick the
draft from the version's notes. Returned as 400.

## gateway.not-comparable

flock can't compare these two versions: one isn't upstream, there's no earlier version to compare with, or the
ecosystem's packages aren't archives flock reads (container images). Returned as 400.

## gateway.archive-too-large

A version's archive, its file count or its unpacked size is over the limits in `Gateway:Compare` (64 MB, 20,000
files, 512 MB by default), so flock won't read it. Returned as 422.

## gateway.archive-mismatch

An archive upstream doesn't match the hash flock approved it with, or the one upstream publishes. flock reads
nothing from it. Returned as 409.

## gateway.invalid-archive

The archive isn't a readable tar.gz or zip, or holds a path that leaves the archive. Returned as 422.

## unexpected

flock hit an error it didn't expect. Nothing about the internals is returned.
Quote the `traceId` from the response when you raise an issue.
