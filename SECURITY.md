# Security policy

flock sits on the software supply-chain path, so we treat any
way to fetch an unapproved package through it as a security bug.

Please report vulnerabilities privately through GitHub's
**Security → Report a vulnerability** on this repository, not in a public issue.
Include the request that got through, the policy bundle state, and the
version or commit you tested.

## Automated security work

Every week Claude triages open code scanning, Dependabot and secret scanning alerts and scans for new
supply-chain threats and defences; every night every provider is checked against the live registries, and
a hash that changes for a published version is raised for a person, never fixed automatically. See
[docs/maintenance.md](docs/maintenance.md).
