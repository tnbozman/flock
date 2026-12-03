# Installing Python packages through flock

flock's gate speaks the Python Package Index's simple API at `/pypi/simple/` ([PEP 503](https://peps.python.org/pep-0503/)
HTML and [PEP 691](https://peps.python.org/pep-0691/) JSON), so `pip`, `uv`, Poetry and pip-tools work
unchanged. Only approved releases appear, and only their approved files; everything else is
invisible to the resolver, and a direct download of an unapproved file is refused with the reason.

## Developers

Make a personal access token in flock (**Access tokens** in the web app), then give it to pip as
the password. pip and uv send it as HTTP Basic credentials; the username is ignored:

```sh
pip config set global.index-url "https://__token__:flock_...@flock.example.com/pypi/simple/"
# or, per command
uv pip install --index-url "https://__token__:$FLOCK_TOKEN@flock.example.com/pypi/simple/" -r requirements.txt
```

Keep the token out of shell history and files you commit: a keyring, `PIP_INDEX_URL` in your
environment, or `~/.netrc` (`machine flock.example.com login __token__ password flock_...`) all work.
A token from your identity provider for flock's API audience works as a Bearer token too.

## Asking for packages

Packages join the flock a whole tree at a time, from a fully pinned, hashed `requirements.txt`.
Make it against the public index, so flock can see the releases it doesn't have yet:

```sh
pip-compile --generate-hashes --index-url=https://pypi.org/simple/ requirements.in
# or
uv pip compile --generate-hashes --index-url=https://pypi.org/simple/ requirements.in -o requirements.txt
```

Then send `requirements.txt` from **Requests** in the web app (choose **PyPI**). flock reads:

- `name==version` pins only. A range, or a line with no hashes, is turned away with the command
  above, because flock can't approve what it can't pin to bytes.
- `--hash=sha256:...` for each file of the release. Together they are the release's integrity (below).
- pip-compile's `# via` comments, to tell direct dependencies (`via -r requirements.in`) from the
  rest. Editable installs (`-e`), nested files (`-r`), URLs and paths are listed and left out.

A reviewer approves or rejects the tree as a whole, after the same vet check as npm: advisories
and malware reports, KEV and EPSS, look-alike names, and whether a release has a wheel (one that
only ships an sdist runs its build when installed).

## What the gate does

- **Index pages** (`/pypi/simple/<project>/`): fetched from upstream on every request and filtered
  to the approved releases' files, with file links rewritten to point back through the gate.
  JSON when the client asks for `application/vnd.pypi.simple.v1+json`, HTML otherwise. Names are
  normalized as PEP 503 says, so `Six`, `six` and `SIX` are one project.
- **Files** (`/pypi/files/<project>/<version>/<file>`): streamed from upstream, never stored, and
  verified against the sha256 that was approved. A file that isn't part of an approved release is
  refused with `403 gateway.not-approved`; bytes that don't match are `502 gateway.integrity-mismatch`.
- **Upstream** must speak PEP 691 JSON (pypi.org does). Files are fetched only from the index's own
  host or from `Providers:pypi:FileHosts` (default `files.pythonhosted.org`).

### A release's integrity

A Python release is several files (wheels for each platform, an sdist), so flock records one
integrity per release: the sha256 over its files' sha256 hashes, sorted, lower-case hex, one per
line. A hashed `requirements.txt` lists the same hashes, so a request's integrity is the same value.

When flock serves a release it checks that digest against upstream's files. A file added to the
release after approval (a new wheel, say) isn't part of the approved set, so it's hidden rather
than served unreviewed. A file removed or replaced changes the digest: the release is hidden and
`flock.gateway.integrity-mismatch.v1` is raised. A release whose files are all yanked is a lost
sheep (see [advisories.md](advisories.md#the-head-count)).

## Configuration

| Setting | Default | What |
| --- | --- | --- |
| `Providers:pypi:Upstream` | `https://pypi.org/simple/` | The index flock filters |
| `Providers:pypi:FileHosts` | `files.pythonhosted.org` | Hosts files may be fetched from, besides the index's own |
| `Providers:pypi:Timeout` | `00:00:30` | Per upstream call |
