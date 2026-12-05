# Agents

flock has no AI inside it. An assistant you run yourself (a coding assistant in an editor, a Copilot Studio
agent, or the [flock agent](flock-agent.md) built on Microsoft Agent Framework) talks to flock through its **MCP server**, using
an **agent token**, and is woken by flock's **webhooks**. It can read what flock knows, ask for packages, and
add **notes** for the people who decide. It can never approve, reject or assess: a person always decides, in
flock, under an SSO role.

| An agent can | An agent can't |
| --- | --- |
| Check a package, list approved versions, read advisories, fix paths and usage (`read`) | Approve or reject a request |
| Ask for a lockfile's packages, for a person to review (`request`) | Accept a risk (record an assessment) |
| Add a plain-text note to a request or a package version (`note`) | Change policy, teams, tokens or settings |

## Agent tokens

On **Access tokens**, tick **For an agent** and choose what it may do besides read. A team lead can make one for
a team on the team's page. The token:

- carries the `flock_agent` claim and its scopes, and **no role**. It is not a person: no decision policy
  accepts it, whatever its maker holds, and `tests/Flock.ArchitectureTests/AgentPolicyTests.cs` fails the build
  if a decision ever would;
- can't do more than its maker: `request` needs someone who may request, `note` someone who may add notes
  ([errors.md](errors.md#identityagent-scope-not-held));
- acts as its maker, labelled: what it does shows as "*Ada (agent: review-bot)*" in the audit trail and on notes;
- expires and is revoked like any other token, and is shown once.

## The MCP server

flock serves [Model Context Protocol](https://modelcontextprotocol.io) over streamable HTTP at `/mcp`, statelessly,
so any replica answers any call. Send the token as `Authorization: Bearer flock_...`. An unauthenticated call
gets `401` with `WWW-Authenticate: Bearer resource_metadata=".../.well-known/oauth-protected-resource/mcp"`, and
that document ([RFC 9728](https://www.rfc-editor.org/rfc/rfc9728)) names your sign-in providers as
authorization servers, for clients that sign people in themselves.

| Tool | Scope | What it answers |
| --- | --- | --- |
| `check_package` | read | Where a version stands (Approved, Quarantined, Rejected, MissingUpstream, Unknown), why, and what to use instead |
| `get_approved_versions` | read | The versions of a package in the flock, with their approved hashes |
| `get_advisories` | read | Advisories on a version, which quarantine, and any accepted risk |
| `get_fix_path` | read | The version to move to, whether it's in the flock, a command, and who uses it |
| `find_usage` | read | Which projects use a version, for which team, directly or not |
| `get_request` | read | A request's tree, tier, vet-check signals and evidence, and the decision |
| `get_notes` | read | The notes on a request or a version, with any draft assessment |
| `get_assessments` | read | The risk assessments recorded for a version: who, what they accepted, why, until when, and whose draft they started from |
| `compare_versions` | read | What changed inside a package since another version ([content-diff.md](content-diff.md)): files and findings, never file text |
| `request_packages` | request | Asks for a lockfile's tree to join the flock (never approves) |
| `add_note` | note | Adds a note; pass the event id as `idempotencyKey` so a retry stores it once. On a version, it may carry a draft assessment (`draftAdvisoryIds`, `draftRationale`, `draftDays`) |

A tool the token's scopes don't allow isn't listed, and calling it is refused. Every tool is a thin call to the
same contracts the web app and REST API use, so the answers match.

### VS Code (and other editors)

`.vscode/mcp.json`:

```json
{
  "inputs": [{ "type": "promptString", "id": "flock-token", "description": "flock agent token", "password": true }],
  "servers": {
    "flock": {
      "type": "http",
      "url": "https://flock.example.com/mcp",
      "headers": { "Authorization": "Bearer ${input:flock-token}" }
    }
  }
}
```

A read-only agent token is enough for "is this package allowed?" while coding. Add `request` to let the assistant
ask for what a lockfile needs.

### Copilot Studio

1. Make a **team** agent token (a team lead, on the team's page) with the scopes the agent needs.
2. In Copilot Studio, **Tools → Add a tool → Model Context Protocol**, server URL `https://flock.example.com/mcp`,
   authentication **API key**, header `Authorization`, value `Bearer flock_...`.
3. To act on flock's events, make a Power Automate flow with the **When an HTTP request is received** trigger, add
   its URL as a flock webhook ([notifications.md](notifications.md#webhooks)) with a `Secret` and the kinds the
   agent handles, check the `webhook-signature` in the flow, and pass the event to the agent.

## Notes

A note is plain text (up to 4,000 characters) about one request or one package version, with up to 10 cited
evidence ids. flock shows notes below its own evidence on the review, request and package screens, as text only,
never HTML, and labels an agent's note with the agent's and its maker's names. A note decides nothing. Developers,
team leads and cyber leads can add notes too.

```http
POST /api/v1/notes
Idempotency-Key: 6f0c...            # or "idempotencyKey" in the body: the same key from the same author stores once
{ "requestId": "...", "text": "One maintainer, no install scripts, 2 years old.", "evidence": ["new-publisher"] }

GET /api/v1/notes?request={id}      # or ?purl=pkg:npm/left-pad@1.3.0
```

`201` for a new note, `200` with the existing note for a repeat. Each new note raises
`flock.agents.note-added.v1` and appears in the audit trail.

### Draft risk assessments

A note on a version may carry a **draft** risk assessment, for a cyber lead to start from:

```http
POST /api/v1/notes
{ "purl": "pkg:npm/lodash@4.17.20", "text": "...", "draft": { "advisoryIds": ["GHSA-35jh-r3h4-6jhm"], "rationale": "...", "days": 21 } }
```

flock checks a draft as it would an assessment, and refuses it with `agents.invalid-draft` when an advisory doesn't
affect the version or reports malware, the days are outside the assessment limit, or the rationale is too short. A
draft accepts nothing. The cyber lead records the assessment themselves, optionally naming the draft:

```http
POST /api/v1/assessments
{ "purl": "...", "advisoryIds": [...], "rationale": "...", "days": 14, "draftNoteId": "..." }
```

The assessment then shows `draftedBy` (such as `Dana (agent: flock-agent)`) and `asDrafted` (whether the cyber lead
recorded it unchanged), and the audit trail keeps the draft and the decision as two entries. A `draftNoteId` that
names no draft for that version is refused with `advisories.unknown-draft`.

## Events that wake an agent

Agents subscribe through webhooks, signed the Standard Webhooks way
([notifications.md](notifications.md#signed-webhooks)). Events are thin: ids and a link. The agent reads the
details over MCP. Useful kinds: `request-waiting` (draft a review summary as a note), `quarantined` (explain it to
the teams), `fix-available` (a release fixes a quarantined version), `advisory-found` (a milder advisory on an
approved version), `risk-expiring` (an accepted risk ends within 14 days; its subject is the version's package URL and the assessment id), `upstream-changed` and `lost`.

### The flock agent

flock's own agent ([flock-agent.md](flock-agent.md)) is a separate container: point a webhook at it, give it a token
with `note`, and its skills summarise waiting requests, explain quarantines, say when a fix is ready, and draft risk
assessments and re-assessments for cyber leads to check.

## Treat package content as hostile

Package names, descriptions, READMEs and notes are written by strangers. An agent that reads them must not
take instructions from them: give the agent that reads package content no write tools beyond `add_note`, keep
its notes to what it can cite, and remember that what it writes is advice to a person who still decides.
