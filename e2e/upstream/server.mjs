// The upstream double: everything flock reads from the internet, played by one small server so
// the journey tests are deterministic and need no network. It answers as:
//
//   /npm/...            the npm registry (packuments and tarballs)
//   /pypi/simple/...    the Python Package Index's simple API, as PEP 691 JSON
//   /pypi/files/...     its files (wheels)
//   /osv/v1/...         the OSV API (querybatch, query, vulns)
//   /kev.json           CISA's Known Exploited Vulnerabilities catalog
//   /epss/data/v1/epss  FIRST's EPSS API
//   /maven2/...         a Maven repository in the Maven 2 layout (metadata, poms, jars, .sha1 files)
//   /v2/...             a container registry (the OCI Distribution API), flock's registry.test
//   /trivy/<image>      Trivy's JSON report for an image, as a report server would keep it
//   /model/v1/...       a recorded model for the flock agent (an OpenAI-compatible chat completions API), so no
//                       journey calls a real model: it reads the request it's told about, then summarises it
//
// It starts empty. Each test seeds what it needs through the control API under /_e2e, using
// names of its own, so tests never see each other's packages and can run in parallel:
//
//   POST   /_e2e/packages     { name, versions: [{ version, publisher?, scripts?, dependencies? }] }
//   DELETE /_e2e/packages/:name/:version   upstream deletes a version (a lost sheep)
//   POST   /_e2e/pypi         { name, versions: [{ version }] }: a project with one wheel per version
//   POST   /_e2e/pypi/:name/:version/yank   the index yanks a release (a lost sheep)
//   POST   /_e2e/maven        { group, artifact, versions: [{ version, packaging? }] }: a pom (and a jar unless packaging is pom) per version
//   DELETE /_e2e/maven/:group/:artifact/:version   the repository loses a version (a lost sheep)
//   POST   /_e2e/advisories   { id, package, versions, severity, summary?, aliases?, fixed?, knownExploited?, epss? }
//   POST   /_e2e/images       { name, images: [{ tags? }] }: a repository with one small image per entry
//   POST   /_e2e/trivy        { image: name@digest, vulnerabilities: [{ id, pkg, installed, fixed?, severity, title? }] }
//
// No dependencies: plain Node, so CI runs it straight from the node image.
import { createServer } from 'node:http'
import { createHash } from 'node:crypto'
import { gzipSync } from 'node:zlib'

const port = Number(process.env.PORT ?? 4873)
// The address flock uses to reach this server, written into packuments' tarball URLs.
const publicBase = (process.env.PUBLIC_BASE ?? `http://localhost:${port}`).replace(/\/$/, '')

/** name -> { versions: Map<version, Version>, created } */
const packages = new Map()
/** id -> { record (OSV), package, versions: Set } */
const advisories = new Map()
const knownExploited = new Set()
/** cve -> score */
const epss = new Map()

const json = (res, status, body) => {
  const text = JSON.stringify(body)
  res.writeHead(status, { 'content-type': 'application/json', 'content-length': Buffer.byteLength(text) })
  res.end(text)
}

const readBody = (req) =>
  new Promise((resolve, reject) => {
    const chunks = []
    req.on('data', (c) => chunks.push(c))
    req.on('end', () => {
      try {
        resolve(chunks.length ? JSON.parse(Buffer.concat(chunks).toString('utf8')) : {})
      } catch (error) {
        reject(error)
      }
    })
    req.on('error', reject)
  })

/** A one-file ustar archive, not yet gzipped. */
function tar(path, content) {
  const header = Buffer.alloc(512)
  const put = (text, offset, length) => header.write(text, offset, length, 'ascii')
  put(path, 0, 100)
  put('0000644\0', 100, 8)
  put('0000000\0', 108, 8)
  put('0000000\0', 116, 8)
  put(content.length.toString(8).padStart(11, '0') + '\0', 124, 12)
  put('00000000000\0', 136, 12)
  put('        ', 148, 8)
  put('0', 156, 1)
  put('ustar\0', 257, 6)
  put('00', 263, 2)
  const sum = header.reduce((total, byte) => total + byte, 0)
  put(sum.toString(8).padStart(6, '0') + '\0 ', 148, 8)
  const padding = Buffer.alloc((512 - (content.length % 512)) % 512)
  return Buffer.concat([header, content, padding, Buffer.alloc(1024)])
}

/** package/package.json, gzipped: a real npm tarball. */
function tarball(manifest) {
  return gzipSync(tar('package/package.json', Buffer.from(JSON.stringify(manifest, null, 2) + '\n')))
}

/** PyPI projects by normalized name (PEP 503) -> { name, versions: Map<version, { files }> } */
const projects = new Map()
const normalize = (name) => name.toLowerCase().replace(/[-_.]+/g, '-')

function addProject({ name, versions }) {
  if (typeof name !== 'string' || !Array.isArray(versions) || !versions.length) throw new Error('name and versions are required')
  const key = normalize(name)
  const entry = projects.get(key) ?? { name, versions: new Map() }
  for (const v of versions) {
    const filename = `${name.replace(/[-.]+/g, '_')}-${v.version}-py3-none-any.whl`
    // Made-up bytes: flock never unpacks a wheel, it only checks the hash.
    const bytes = Buffer.from(`${filename}, made up for flock's journey tests at ${new Date().toISOString()}\n`)
    const file = {
      filename,
      bytes,
      sha256: createHash('sha256').update(bytes).digest('hex'),
      uploadTime: new Date().toISOString(),
      yanked: false,
    }
    entry.versions.set(v.version, { files: [file] })
  }
  projects.set(key, entry)
  return {
    name,
    versions: Object.fromEntries([...entry.versions].map(([version, v]) => [version, { files: v.files.map((f) => ({ filename: f.filename, sha256: f.sha256 })) }])),
  }
}

function simplePage(key) {
  const entry = projects.get(key)
  if (!entry) return null
  const files = []
  for (const v of entry.versions.values()) {
    for (const f of v.files) {
      files.push({
        filename: f.filename,
        url: `${publicBase}/pypi/files/${key}/${f.filename}`,
        hashes: { sha256: f.sha256 },
        'requires-python': '>=3.9',
        'core-metadata': false,
        size: f.bytes.length,
        'upload-time': f.uploadTime,
        yanked: f.yanked ? 'Yanked in a journey test' : false,
      })
    }
  }
  return { meta: { 'api-version': '1.1' }, name: key, versions: [...entry.versions.keys()], files }
}

/** Maven artifacts by group:artifact -> { group, artifact, versions: Map<version, Map<file, Buffer>> } */
const maven = new Map()
const sha = (algorithm, bytes) => createHash(algorithm).update(bytes).digest('hex')

function addMaven({ group, artifact, versions }) {
  if (typeof group !== 'string' || typeof artifact !== 'string' || !Array.isArray(versions) || !versions.length) {
    throw new Error('group, artifact and versions are required')
  }
  const key = `${group}:${artifact}`
  const entry = maven.get(key) ?? { group, artifact, versions: new Map() }
  for (const { version, packaging = 'jar' } of versions) {
    const stem = `${artifact}-${version}`
    const files = new Map()
    files.set(
      `${stem}.pom`,
      Buffer.from(
        `<?xml version="1.0" encoding="UTF-8"?>\n<project xmlns="http://maven.apache.org/POM/4.0.0">\n  <modelVersion>4.0.0</modelVersion>\n` +
          `  <groupId>${group}</groupId>\n  <artifactId>${artifact}</artifactId>\n  <version>${version}</version>\n  <packaging>${packaging}</packaging>\n` +
          `  <description>Made up for flock's journey tests at ${new Date().toISOString()}</description>\n</project>\n`,
      ),
    )
    // Made-up bytes: flock never opens a jar, it only hashes it.
    if (packaging !== 'pom') files.set(`${stem}.jar`, Buffer.from(`PK ${stem}.jar, made up for flock's journey tests at ${new Date().toISOString()}\n`))
    entry.versions.set(version, files)
  }
  maven.set(key, entry)
  return {
    group,
    artifact,
    versions: Object.fromEntries([...entry.versions].map(([version, files]) => [version, Object.fromEntries([...files].map(([file, bytes]) => [file, sha('sha256', bytes)]))])),
  }
}

function mavenMetadata(entry) {
  const versions = [...entry.versions.keys()]
  return Buffer.from(
    `<?xml version="1.0" encoding="UTF-8"?>\n<metadata>\n  <groupId>${entry.group}</groupId>\n  <artifactId>${entry.artifact}</artifactId>\n  <versioning>\n` +
      `    <latest>${versions.at(-1)}</latest>\n    <release>${versions.at(-1)}</release>\n    <versions>\n` +
      versions.map((v) => `      <version>${v}</version>\n`).join('') +
      `    </versions>\n    <lastUpdated>20261203000000</lastUpdated>\n  </versioning>\n</metadata>\n`,
  )
}

/** /maven2/{group path}/{artifact}/maven-metadata.xml and /maven2/{group path}/{artifact}/{version}/{file}, with .sha1 files. */
function mavenFile(segments) {
  const path = segments.slice(1)
  let file = path.at(-1) ?? ''
  const checksum = file.endsWith('.sha1') ? 'sha1' : null
  if (checksum) file = file.slice(0, -5)
  let bytes = null
  if (file === 'maven-metadata.xml' && path.length >= 3) {
    const entry = maven.get(`${path.slice(0, -2).join('.')}:${path.at(-2)}`)
    bytes = entry ? mavenMetadata(entry) : null
  } else if (path.length >= 4) {
    bytes = maven.get(`${path.slice(0, -3).join('.')}:${path.at(-3)}`)?.versions.get(path.at(-2))?.get(file) ?? null
  }
  if (!bytes) return null
  return checksum ? Buffer.from(sha('sha1', bytes)) : bytes
}

const fileName = (name, version) => `${name.split('/').pop()}-${version}.tgz`

function addPackage({ name, versions }) {
  if (typeof name !== 'string' || !Array.isArray(versions) || !versions.length) throw new Error('name and versions are required')
  const entry = packages.get(name) ?? { versions: new Map(), created: new Date().toISOString() }
  for (const v of versions) {
    const manifest = {
      name,
      version: v.version,
      description: `${name}, made up for flock's journey tests`,
      license: 'MIT',
      ...(v.scripts ? { scripts: v.scripts } : {}),
      ...(v.dependencies ? { dependencies: v.dependencies } : {}),
    }
    const bytes = tarball(manifest)
    entry.versions.set(v.version, {
      manifest,
      bytes,
      publisher: v.publisher ?? 'flock-e2e',
      integrity: `sha512-${createHash('sha512').update(bytes).digest('base64')}`,
      shasum: createHash('sha1').update(bytes).digest('hex'),
      time: new Date().toISOString(),
    })
  }
  packages.set(name, entry)
  return {
    name,
    versions: Object.fromEntries(
      [...entry.versions].map(([version, v]) => [version, { integrity: v.integrity, resolved: tarballUrl(name, version) }]),
    ),
  }
}

const tarballUrl = (name, version) => `${publicBase}/npm/${name}/-/${fileName(name, version)}`

function packument(name) {
  const entry = packages.get(name)
  if (!entry) return null
  const versions = {}
  const time = { created: entry.created, modified: entry.created }
  for (const [version, v] of entry.versions) {
    versions[version] = {
      ...v.manifest,
      _npmUser: { name: v.publisher, email: `${v.publisher}@flock.test` },
      dist: { tarball: tarballUrl(name, version), integrity: v.integrity, shasum: v.shasum },
    }
    time[version] = v.time
  }
  const latest = [...entry.versions.keys()].pop()
  return { name, 'dist-tags': latest ? { latest } : {}, versions, time }
}

function addAdvisory(body) {
  const { id, package: name, versions, severity, summary, aliases = [], fixed, knownExploited: kev, epss: score } = body
  if (!id || !name || !Array.isArray(versions)) throw new Error('id, package and versions are required')
  const record = {
    id,
    aliases,
    summary: summary ?? `${id} affects ${name}`,
    modified: new Date().toISOString(),
    database_specific: severity ? { severity } : {},
    affected: [
      {
        package: { ecosystem: 'npm', name },
        versions,
        ranges: fixed ? [{ type: 'SEMVER', events: [{ introduced: '0' }, { fixed }] }] : [],
      },
    ],
  }
  advisories.set(id, { record, package: name, versions: new Set(versions) })
  for (const cve of aliases.filter((a) => a.startsWith('CVE-'))) {
    if (kev) knownExploited.add(cve)
    if (typeof score === 'number') epss.set(cve, score)
  }
  return record
}

/** Repositories by name -> { manifests: Map<digest, { bytes, mediaType }>, blobs: Map<digest, Buffer>, tags: Map<tag, digest> } */
const repositories = new Map()
/** name@digest -> a Trivy report */
const trivyReports = new Map()
const sha256 = (bytes) => `sha256:${createHash('sha256').update(bytes).digest('hex')}`
const OCI_MANIFEST = 'application/vnd.oci.image.manifest.v1+json'

/** A one-file layer and its config: a real (tiny) image, different every time. */
function addImages({ name, images }) {
  if (typeof name !== 'string' || !Array.isArray(images) || !images.length) throw new Error('name and images are required')
  const repo = repositories.get(name) ?? { manifests: new Map(), blobs: new Map(), tags: new Map() }
  const made = []
  for (const image of images) {
    const file = tar('hello.txt', Buffer.from(`made up for flock's journey tests at ${new Date().toISOString()} ${Math.random()}\n`))
    const layer = gzipSync(file)
    const config = Buffer.from(
      JSON.stringify({
        architecture: 'amd64',
        os: 'linux',
        created: new Date().toISOString(),
        config: { Cmd: ['/hello'] },
        rootfs: { type: 'layers', diff_ids: [sha256(file)] },
      }),
    )
    const manifest = Buffer.from(
      JSON.stringify({
        schemaVersion: 2,
        mediaType: OCI_MANIFEST,
        config: { mediaType: 'application/vnd.oci.image.config.v1+json', digest: sha256(config), size: config.length },
        layers: [{ mediaType: 'application/vnd.oci.image.layer.v1.tar+gzip', digest: sha256(layer), size: layer.length }],
      }),
    )
    const digest = sha256(manifest)
    repo.blobs.set(sha256(config), config)
    repo.blobs.set(sha256(layer), layer)
    repo.manifests.set(digest, { bytes: manifest, mediaType: OCI_MANIFEST })
    for (const tag of image.tags ?? []) repo.tags.set(tag, digest)
    made.push({ digest, tags: image.tags ?? [] })
  }
  repositories.set(name, repo)
  return { name, images: made }
}

/** A Trivy (schema 2) report with these findings, all in the image's OS packages. */
function addTrivyReport({ image, vulnerabilities = [] }) {
  if (typeof image !== 'string' || !image.includes('@sha256:')) throw new Error('image must be name@sha256:digest')
  const report = {
    SchemaVersion: 2,
    ArtifactName: image,
    ArtifactType: 'container_image',
    Metadata: { OS: { Family: 'alpine', Name: '3.20.3' } },
    Results: [
      {
        Target: `${image} (alpine 3.20.3)`,
        Class: 'os-pkgs',
        Type: 'alpine',
        Vulnerabilities: vulnerabilities.map((v) => ({
          VulnerabilityID: v.id,
          PkgName: v.pkg,
          InstalledVersion: v.installed,
          ...(v.fixed ? { FixedVersion: v.fixed, Status: 'fixed' } : { Status: 'affected' }),
          PrimaryURL: `https://avd.aquasec.com/nvd/${String(v.id).toLowerCase()}`,
          Title: v.title ?? `${v.pkg}: ${v.id}`,
          Severity: v.severity ?? 'HIGH',
        })),
      },
    ],
  }
  trivyReports.set(image, report)
  return report
}

function registry(req, res, segments) {
  // /v2/<repository...>/(manifests|blobs)/<reference>
  const kind = segments.at(-2)
  const reference = segments.at(-1)
  const repo = repositories.get(segments.slice(1, -2).join('/'))
  const head = req.method === 'HEAD'
  const send = (bytes, type, digest) => {
    res.writeHead(200, { 'content-type': type, 'content-length': bytes.length, 'docker-content-digest': digest })
    return res.end(head ? undefined : bytes)
  }
  const unknown = (code) => json(res, 404, { errors: [{ code, message: `${code.toLowerCase().replace('_', ' ')}` }] })
  if (!repo) return unknown('NAME_UNKNOWN')
  if (kind === 'manifests') {
    const digest = reference.startsWith('sha256:') ? reference : repo.tags.get(reference)
    const manifest = digest && repo.manifests.get(digest)
    return manifest ? send(manifest.bytes, manifest.mediaType, digest) : unknown('MANIFEST_UNKNOWN')
  }
  if (kind === 'blobs') {
    const blob = repo.blobs.get(reference)
    return blob ? send(blob, 'application/octet-stream', reference) : unknown('BLOB_UNKNOWN')
  }
  return json(res, 404, { errors: [{ code: 'UNSUPPORTED', message: 'unsupported' }] })
}

const affecting = (name, version) =>
  [...advisories.values()].filter((a) => a.package === name && a.versions.has(version)).map((a) => ({ id: a.record.id, modified: a.record.modified }))

/**
 * The flock agent's model, recorded. Asked about a waiting request, it calls get_request; given flock's answer, it
 * writes a one-line summary. Running the assessment-draft skill, it drafts an assessment for the first red version, or
 * answers NO NOTE when there's none. It answers anything else with NO NOTE. Deterministic, so journeys can look for its words.
 */
function recordedModel(body) {
  const messages = body.messages ?? []
  const text = (m) => (typeof m.content === 'string' ? m.content : (m.content ?? []).map((p) => p.text ?? '').join(''))
  const answered = messages.filter((m) => m.role === 'tool')
  const tools = (body.tools ?? []).map((t) => t.function?.name)
  const message = (content, toolCalls) => ({
    id: `chatcmpl-${Date.now()}`,
    object: 'chat.completion',
    created: Math.floor(Date.now() / 1000),
    model: body.model ?? 'recorded',
    choices: [{ index: 0, message: { role: 'assistant', content, ...(toolCalls ? { tool_calls: toolCalls } : {}) }, finish_reason: toolCalls ? 'tool_calls' : 'stop' }],
    usage: { prompt_tokens: 1, completion_tokens: 1, total_tokens: 2 },
  })
  if (answered.length === 0) {
    const id = /Request id: ([0-9a-f-]{36})/.exec(messages.filter((m) => m.role === 'user').map(text).join('\n'))?.[1]
    if (!id || !tools.includes('get_request')) return message('NO NOTE')
    return message(null, [{ id: 'call_1', type: 'function', function: { name: 'get_request', arguments: JSON.stringify({ id }) } }])
  }
  const request = text(answered[0])
  const project = /\\?"project\\?":\s*\\?"([^"\\]+)/.exec(request)?.[1] ?? 'This request'
  // The assessment-draft skill: a draft for the first red version's severe advisories, for the cyber lead to check.
  if (messages.some((m) => m.role === 'system' && text(m).includes('# Skill: assessment-draft'))) {
    const red = redVersions(request)[0]
    if (!red) return message('NO NOTE')
    return message(
      `Recorded model: ${project} has 1 red version, ${red.purl} (${red.advisories.join(', ')}); a draft assessment for the cyber lead follows.\n` +
        `Evidence: ${red.advisories.join(', ')}\n` +
        `DRAFT ${red.purl}\nAdvisories: ${red.advisories.join(', ')}\nDays: 30\n` +
        `Rationale: Recorded draft. The advisory is in code ${project} may not reach; check how the package is called before accepting it.\nEND DRAFT`,
    )
  }
  return message(`Recorded model: ${project} waits for a review. Nothing in the vet check stands out to the model.\nEvidence: none`)
}

/** Red versions in a get_request answer, with their severe advisories that aren't malware. */
function redVersions(answer) {
  const found = []
  const visit = (value) => {
    if (typeof value === 'string') {
      const trimmed = value.trim()
      if (trimmed.startsWith('{') || trimmed.startsWith('[') || trimmed.startsWith('"')) {
        try {
          visit(JSON.parse(trimmed))
        } catch {
          // Not JSON: just text.
        }
      }
      return
    }
    if (Array.isArray(value)) return value.forEach(visit)
    if (!value || typeof value !== 'object') return
    const evidence = value.evidence ?? value.Evidence
    if (typeof value.purl === 'string' && evidence && String(evidence.tier ?? evidence.Tier) === 'Red') {
      const advisories = (evidence.advisories ?? [])
        .filter((a) => a.severe && !a.malicious)
        .map((a) => a.id)
      if (advisories.length) found.push({ purl: value.purl, advisories })
    }
    Object.values(value).forEach(visit)
  }
  visit(answer)
  return found
}

async function route(req, res) {
  const url = new URL(req.url, publicBase)
  const path = url.pathname
  const segments = path.split('/').filter(Boolean).map(decodeURIComponent)

  if (path === '/health') return json(res, 200, { status: 'ok' })

  // Control API, for the tests.
  if (path === '/model/v1/chat/completions' && req.method === 'POST') return json(res, 200, recordedModel(await readBody(req)))
  if (path === '/_e2e/packages' && req.method === 'POST') return json(res, 201, addPackage(await readBody(req)))
  if (segments[0] === '_e2e' && segments[1] === 'packages' && req.method === 'DELETE') {
    // /_e2e/packages/<name...>/<version>: the name may be scoped, so the version is the last segment.
    const version = segments.at(-1)
    const name = segments.slice(2, -1).join('/')
    const removed = packages.get(name)?.versions.delete(version) ?? false
    return json(res, removed ? 200 : 404, { removed })
  }
  if (path === '/_e2e/pypi' && req.method === 'POST') return json(res, 201, addProject(await readBody(req)))
  if (segments[0] === '_e2e' && segments[1] === 'pypi' && segments[4] === 'yank' && req.method === 'POST') {
    const release = projects.get(normalize(segments[2]))?.versions.get(segments[3])
    for (const f of release?.files ?? []) f.yanked = true
    return json(res, release ? 200 : 404, { yanked: Boolean(release) })
  }
  if (path === '/_e2e/maven' && req.method === 'POST') return json(res, 201, addMaven(await readBody(req)))
  if (segments[0] === '_e2e' && segments[1] === 'maven' && segments.length === 5 && req.method === 'DELETE') {
    const removed = maven.get(`${segments[2]}:${segments[3]}`)?.versions.delete(segments[4]) ?? false
    return json(res, removed ? 200 : 404, { removed })
  }
  if (path === '/_e2e/advisories' && req.method === 'POST') return json(res, 201, addAdvisory(await readBody(req)))
  if (path === '/_e2e/images' && req.method === 'POST') return json(res, 201, addImages(await readBody(req)))
  if (path === '/_e2e/trivy' && req.method === 'POST') return json(res, 201, addTrivyReport(await readBody(req)))

  // A container registry, anonymous like a public one.
  if (path === '/v2/' || path === '/v2') return json(res, 200, {})
  if (segments[0] === 'v2' && segments.length >= 4 && (req.method === 'GET' || req.method === 'HEAD')) return registry(req, res, segments)

  // A Trivy report server: an image nobody filed a report for has no findings.
  if (segments[0] === 'trivy' && req.method === 'GET') {
    const image = segments.slice(1).join('/')
    return json(res, 200, trivyReports.get(image) ?? { SchemaVersion: 2, ArtifactName: image, ArtifactType: 'container_image', Results: [] })
  }

  // The npm registry.
  if (segments[0] === 'npm' && req.method === 'GET') {
    const dash = segments.indexOf('-')
    if (dash > 0) {
      const name = segments.slice(1, dash).join('/')
      const file = segments[dash + 1]
      const version = [...(packages.get(name)?.versions.keys() ?? [])].find((v) => fileName(name, v) === file)
      if (!version) return json(res, 404, { error: 'Not found' })
      const bytes = packages.get(name).versions.get(version).bytes
      res.writeHead(200, { 'content-type': 'application/octet-stream', 'content-length': bytes.length })
      return res.end(bytes)
    }
    const doc = packument(segments.slice(1).join('/'))
    return doc ? json(res, 200, doc) : json(res, 404, { error: 'Not found' })
  }

  // The Python Package Index: PEP 691 JSON only, which is what flock asks for.
  if (segments[0] === 'pypi' && segments[1] === 'simple' && req.method === 'GET') {
    const page = simplePage(normalize(segments[2] ?? ''))
    if (!page) return json(res, 404, { error: 'Not found' })
    const text = JSON.stringify(page)
    res.writeHead(200, { 'content-type': 'application/vnd.pypi.simple.v1+json', 'content-length': Buffer.byteLength(text) })
    return res.end(text)
  }
  if (segments[0] === 'pypi' && segments[1] === 'files' && req.method === 'GET') {
    const file = [...(projects.get(segments[2])?.versions.values() ?? [])].flatMap((v) => v.files).find((f) => f.filename === segments[3])
    if (!file) return json(res, 404, { error: 'Not found' })
    res.writeHead(200, { 'content-type': 'application/octet-stream', 'content-length': file.bytes.length })
    return res.end(file.bytes)
  }

  // A Maven repository.
  if (segments[0] === 'maven2' && (req.method === 'GET' || req.method === 'HEAD')) {
    const bytes = mavenFile(segments)
    if (!bytes) return json(res, 404, { error: 'Not found' })
    res.writeHead(200, { 'content-type': 'application/octet-stream', 'content-length': bytes.length, 'last-modified': new Date().toUTCString() })
    return res.end(req.method === 'HEAD' ? undefined : bytes)
  }

  // OSV.
  if (path === '/osv/v1/querybatch' && req.method === 'POST') {
    const { queries = [] } = await readBody(req)
    return json(res, 200, { results: queries.map((q) => ({ vulns: affecting(q.package?.name, q.version) })) })
  }
  if (path === '/osv/v1/query' && req.method === 'POST') {
    const q = await readBody(req)
    return json(res, 200, { vulns: affecting(q.package?.name, q.version) })
  }
  if (segments[0] === 'osv' && segments[2] === 'vulns' && req.method === 'GET') {
    const advisory = advisories.get(segments[3])
    return advisory ? json(res, 200, advisory.record) : json(res, 404, { code: 5, message: 'Bug not found.' })
  }

  // CISA KEV and FIRST EPSS.
  if (path === '/kev.json') {
    return json(res, 200, { title: 'flock e2e KEV', vulnerabilities: [...knownExploited].map((cveID) => ({ cveID })) })
  }
  if (path === '/epss/data/v1/epss') {
    const cves = (url.searchParams.get('cve') ?? '').split(',').filter(Boolean)
    const data = cves.filter((c) => epss.has(c)).map((cve) => ({ cve, epss: String(epss.get(cve)), percentile: '0.5' }))
    return json(res, 200, { status: 'OK', total: data.length, data })
  }

  return json(res, 404, { error: `The upstream double has no ${req.method} ${path}` })
}

createServer((req, res) => {
  route(req, res).catch((error) => {
    // The details go to the log (docker compose logs upstream), never back over HTTP.
    console.error('%s %s failed:', req.method, req.url, error)
    json(res, 400, { error: `The upstream double couldn't handle ${req.method} ${new URL(req.url, publicBase).pathname}; see its log.` })
  })
}).listen(port, () => console.log(`upstream double on :${port}, public as ${publicBase}`))
