# The allowlist mirror

Decisions are made in flock, by people with the reviewer role, and kept in the Catalogue
module's database with an audit log (`catalogue.version_history`). flock can also write every
package's versions to a Git repository, such as
[`tnbozman/flock-allowlist`](https://github.com/tnbozman/flock-allowlist), so auditors can read
the fold, diff it and blame it with tools they already have.

The mirror is **read-only and one-way**. Editing it changes nothing in flock, and the next write
from flock puts the files back. A merged pull request there is not an approval.

## What it writes

One file per package, at `<ecosystem>/<name>.yaml` (scoped npm packages nest:
`npm/@types/node.yaml`), newest version first:

```yaml
# Written by flock. A read-only mirror for audit: decisions are made in flock, not here.
name: "left-pad"
versions:
  - version: "1.3.0"
    state: approved
    hash: "sha512-XI5MPzVNApjAyhQzphX8BkmKsKUxD4LdyK24iZeQGinBN9yTQT3bFlCBy/aVx2HrNcqQGsdot8ghrjyrvMCoEA=="
    decided_by: "Sam Shepherd"
    decided_by_id: "keycloak:4b1c..."
    decided_at: "2026-12-03T04:12:09Z"
    request: "6f0c..."
    reason: "Small and stable."
```

States are `approved`, `rejected`, `quarantined` and `missing_upstream`; a rejection may carry an
`alternative` package URL. Every value is a JSON-quoted string, so free text can't change the
file's structure.

At start-up flock writes every package once; after that, each decision queues the packages it
changed and flock writes them together as one commit a couple of seconds later. If the mirror
can't be written, flock logs it (event 2102), backs off and tries again. Decisions never wait for
the mirror.

## Settings

| Setting | Meaning |
| --- | --- |
| `Catalogue:Mirror:Kind` | `github`, `directory`, or empty for no mirror (the default) |
| `Catalogue:Mirror:Repository` | GitHub: `owner/name` |
| `Catalogue:Mirror:Token` | GitHub: a token that can write the repository's contents, and nothing else |
| `Catalogue:Mirror:Branch` | GitHub: the branch to commit to. Default `main` |
| `Catalogue:Mirror:ApiUrl` | GitHub: the API address, for GitHub Enterprise Server. Default `https://api.github.com/` |
| `Catalogue:Mirror:Path` | Directory: where to write the files, for example a volume another job commits from |
| `Catalogue:Mirror:Delay` | How long to gather changes into one commit. Default `00:00:02` |

For GitHub, use a fine-grained personal access token or a GitHub App installation token limited
to the mirror repository with **Contents: read and write**. flock commits through the Git Data
API, so the container needs no `git`. Protect the branch so only that token can push to it.
