# What changed inside a version

A new version of a package you already trust is mostly the same code. When it isn't (a new install script, a new
network address, a blob of base64, a native binary), a reviewer should know before approving it. flock compares
the files inside two versions and says what changed and what in the change is worth a look. There's no AI in it:
it's file lists and plain pattern matching.

```http
GET /api/v1/compare?purl=pkg:npm/left-pad@1.3.0              # with the version before it upstream
GET /api/v1/compare?purl=pkg:npm/left-pad@1.3.0&from=1.2.0   # with a version you name
```

Anyone who can read flock can compare. The **What changed** link next to a version waiting for a decision on the
request and review screens shows the same, and the flock agent reads it through the `compare_versions` MCP tool.

```json
{
  "from": { "purl": "pkg:npm/left-pad@1.2.0", "fileName": "left-pad-1.2.0.tgz", "integrity": "sha512-...", "approved": true, "files": 6, "bytes": 4012 },
  "to":   { "purl": "pkg:npm/left-pad@1.3.0", "fileName": "left-pad-1.3.0.tgz", "integrity": "sha512-...", "approved": false, "files": 7, "bytes": 5120 },
  "unchanged": 2,
  "added":   [{ "path": "install.js", "after": 2048 }],
  "removed": [],
  "changed": [{ "path": "package.json", "before": 600, "after": 700 }],
  "findings": [{ "code": "install-script-added", "path": "package.json", "detail": "postinstall: node install.js" }],
  "addedCount": 1, "removedCount": 0, "changedCount": 1
}
```

## No file text, no bytes kept

Package contents are hostile input. flock:

- downloads each archive **into memory** with a size cap, never to disk, and keeps nothing afterwards (there is no
  cache, as everywhere in flock);
- checks the archive against **its hash before reading a byte of it**: the approval's hash for a version in the
  flock, upstream's for one that isn't. An approved version whose upstream bytes changed is refused
  (`gateway.archive-mismatch`), as a download would be;
- returns **file names, sizes and finding codes**, never a file's text. A finding's `detail` is a short fragment
  (a host name, a script line, a matched call), so a planted paragraph can't ride along;
- strips the archive's top folder and the version number from paths, so `package/` and `six-1.16.0/` line up.

Comparing decides nothing and changes no tier: it's evidence for the person who decides.

## Findings

Only new things in added or changed files are reported, so a package that always had an install script doesn't
alarm anyone each release, except `text-addresses-ai`, which is always reported.

| Code | What it means |
| --- | --- |
| `install-script-added` / `install-script-changed` | Something runs at install: npm lifecycle scripts, `binding.gyp`, `setup.py`, `.pth` files, NuGet `build/*.props`/`*.targets`, `tools/install.ps1` |
| `network-endpoint` | A new URL or host in code |
| `process-spawn` | Code that starts other programs (`child_process`, `subprocess`, `Process.Start`, `Runtime.exec`) |
| `dynamic-code` | Code that runs code built at run time (`eval`, `new Function`, `exec(compile(...))`, `vm.runInContext`, `Assembly.Load`, `Invoke-Expression`) |
| `encoded-payload` | A base64 run of 2,000 characters or more |
| `secret-access` | Reads credentials: `.npmrc`, SSH keys, AWS credentials, registry tokens in environment variables, `/etc/passwd`, Docker and Kubernetes configs, browser login data |
| `native-binary` / `native-binary-changed` | An executable or native library (ELF, Mach-O, Windows executables, `.node`, `.so`, `.dylib`, `.pyd`). In NuGet, only under `native/`, ELF, Mach-O or `.exe`, since managed assemblies are what a NuGet package is for |
| `text-addresses-ai` | Text that talks to an AI ("ignore previous instructions"), in code, docs or anywhere. The flock agent writes no draft when it sees one |

Docs and licence files are checked only for `text-addresses-ai`. Files over 4 MB are listed but not scanned.

## Ecosystems

| Ecosystem | Archive compared |
| --- | --- |
| npm | The tarball |
| PyPI | The sdist (`.tar.gz` or `.zip`), else a pure-Python wheel |
| NuGet | The `.nupkg` |
| Maven | The main jar, war, ear, aar or rar |
| OCI | Not compared: an image isn't one archive (`gateway.not-comparable`) |

## Limits

`Gateway:Compare` sets how much flock reads, per comparison and per replica:

| Setting | Default |
| --- | --- |
| `MaxArchiveBytes` | 64 MB per archive |
| `MaxFiles` | 20,000 files |
| `MaxUnpackedBytes` | 512 MB unpacked |
| `MaxScannedFileBytes` | 4 MB per scanned file |
| `Timeout` | 1 minute |
| `MaxConcurrent` | 2 comparisons at once on each replica |

Over a limit, flock answers `gateway.archive-too-large` (422) rather than read part of a package. Errors are in
[errors.md](errors.md).
