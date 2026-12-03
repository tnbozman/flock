import { randomUUID } from 'node:crypto'
import type { APIRequestContext } from '@playwright/test'
import { env } from './env'

/** A version the upstream double serves. */
export interface Published {
  name: string
  version: string
  integrity: string
  resolved: string
  /** pkg:npm/<name>@<version> */
  purl: string
}

export interface VersionSpec {
  version?: string
  publisher?: string
  scripts?: Record<string, string>
}

/** A Python release the upstream double serves: one wheel. */
export interface PythonRelease {
  name: string
  version: string
  /** The wheel's file name and sha256, as the package index lists it. */
  file: string
  sha256: string
  /** pkg:pypi/<name>@<version> */
  purl: string
}

/** A Maven version the upstream double's repository serves: a pom and, unless it's pom-only, a jar. */
export interface MavenRelease {
  group: string
  artifact: string
  version: string
  /** group/artifact, as flock names it */
  name: string
  /** sha256 of each file, by file name */
  files: Record<string, string>
  /** Where the repository keeps a file of it: {group path}/{artifact}/{version}/{file} */
  path(file: string): string
  /** pkg:maven/<group>/<artifact>@<version> */
  purl: string
}

/** An image the upstream double's registry serves, as flock names it (registry first). */
export interface Image {
  /** registry.test/<repository> */
  name: string
  digest: string
  tags: string[]
  /** name@digest, the way to pin it */
  ref: string
  /** pkg:oci/<name>@<digest> */
  purl: string
}

/** A finding in an image's Trivy report. */
export interface ImageVulnerability {
  id: string
  pkg: string
  installed: string
  fixed?: string
  severity?: 'LOW' | 'MEDIUM' | 'HIGH' | 'CRITICAL'
  title?: string
}

/** The registry flock knows the double's container registry as (Providers:oci:Registries in compose.e2e.yaml). */
export const imageRegistry = process.env.E2E_IMAGE_REGISTRY ?? 'registry.test'

export interface AdvisorySpec {
  id?: string
  severity?: 'LOW' | 'MODERATE' | 'HIGH' | 'CRITICAL'
  summary?: string
  cve?: string
  knownExploited?: boolean
  epss?: number
  fixed?: string
}

/** A name no other test uses, so parallel tests never share packages. */
export function uniqueName(label: string, scope?: string): string {
  const name = `e2e-${label}-${randomUUID().slice(0, 8)}`
  return scope ? `${scope}/${name}` : name
}

const purl = (name: string, version: string) => `pkg:npm/${name.replace(/^@/, '%40')}@${version}`

/**
 * The control side of the upstream double (e2e/upstream/server.mjs): publish made-up packages to its
 * npm registry and file advisories in its OSV, KEV and EPSS feeds.
 */
export class Upstream {
  constructor(private readonly request: APIRequestContext) {}

  /** Publishes a package with one or more versions and returns them as flock will see them. */
  async publish(name: string, ...versions: VersionSpec[]): Promise<Published[]> {
    const specs = versions.length ? versions : [{}]
    const response = await this.request.post(`${env.upstream}/_e2e/packages`, {
      data: { name, versions: specs.map((v) => ({ version: v.version ?? '1.0.0', publisher: v.publisher, scripts: v.scripts })) },
    })
    if (!response.ok()) throw new Error(`The upstream double refused ${name}: ${response.status()} ${await response.text()}`)
    const body = (await response.json()) as { versions: Record<string, { integrity: string; resolved: string }> }
    return specs.map((v) => {
      const version = v.version ?? '1.0.0'
      const { integrity, resolved } = body.versions[version]!
      return { name, version, integrity, resolved, purl: purl(name, version) }
    })
  }

  /** Publishes a Python project to the double's package index, one wheel per version. */
  async publishPython(name: string, ...versions: string[]): Promise<PythonRelease[]> {
    const wanted = versions.length ? versions : ['1.0.0']
    const response = await this.request.post(`${env.upstream}/_e2e/pypi`, { data: { name, versions: wanted.map((version) => ({ version })) } })
    if (!response.ok()) throw new Error(`The upstream double refused ${name}: ${response.status()} ${await response.text()}`)
    const body = (await response.json()) as { versions: Record<string, { files: { filename: string; sha256: string }[] }> }
    return wanted.map((version) => {
      const [file] = body.versions[version]!.files
      return { name, version, file: file!.filename, sha256: file!.sha256, purl: `pkg:pypi/${name}@${version}` }
    })
  }

  /** Publishes a Maven artifact to the double's repository, a pom and a jar per version. */
  async publishMaven(group: string, artifact: string, ...versions: string[]): Promise<MavenRelease[]> {
    const wanted = versions.length ? versions : ['1.0.0']
    const response = await this.request.post(`${env.upstream}/_e2e/maven`, { data: { group, artifact, versions: wanted.map((version) => ({ version })) } })
    if (!response.ok()) throw new Error(`The upstream double refused ${group}:${artifact}: ${response.status()} ${await response.text()}`)
    const body = (await response.json()) as { versions: Record<string, Record<string, string>> }
    return wanted.map((version) => ({
      group,
      artifact,
      version,
      name: `${group}/${artifact}`,
      files: body.versions[version]!,
      path: (file: string) => `${group.replaceAll('.', '/')}/${artifact}/${version}/${file}`,
      purl: `pkg:maven/${group}/${artifact}@${version}`,
    }))
  }

  /** The Maven repository loses a version: flock's head count finds it lost. */
  async loseMaven(release: MavenRelease): Promise<void> {
    const response = await this.request.delete(`${env.upstream}/_e2e/maven/${release.group}/${release.artifact}/${release.version}`)
    if (!response.ok()) throw new Error(`The upstream double couldn't remove ${release.purl}: ${response.status()}`)
  }

  /** Pushes images to the double's registry: one per entry, each tagged as given. */
  async publishImages(repository: string, ...images: { tags?: string[] }[]): Promise<Image[]> {
    const response = await this.request.post(`${env.upstream}/_e2e/images`, { data: { name: repository, images: images.length ? images : [{}] } })
    if (!response.ok()) throw new Error(`The upstream double refused images for ${repository}: ${response.status()} ${await response.text()}`)
    const body = (await response.json()) as { images: { digest: string; tags: string[] }[] }
    const name = `${imageRegistry}/${repository}`
    return body.images.map(({ digest, tags }) => ({ name, digest, tags, ref: `${name}@${digest}`, purl: `pkg:oci/${name}@${digest}` }))
  }

  /** Files Trivy's report for an image. An image with no report has no findings. */
  async trivy(image: Image, vulnerabilities: ImageVulnerability[]): Promise<void> {
    const response = await this.request.post(`${env.upstream}/_e2e/trivy`, { data: { image: image.ref, vulnerabilities } })
    if (!response.ok()) throw new Error(`The upstream double refused a Trivy report for ${image.ref}: ${response.status()}`)
  }

  /** The package index yanks a release: pip won't pick it, and flock's head count finds it lost. */
  async yank(release: PythonRelease): Promise<void> {
    const response = await this.request.post(`${env.upstream}/_e2e/pypi/${release.name}/${release.version}/yank`)
    if (!response.ok()) throw new Error(`The upstream double couldn't yank ${release.purl}: ${response.status()}`)
  }

  /** Files an advisory against versions. CRITICAL and HIGH are severe, so they quarantine. Returns its id. */
  async advise(versions: Published[], spec: AdvisorySpec = {}): Promise<string> {
    const id = spec.id ?? `GHSA-e2e-${randomUUID().slice(0, 4)}-${randomUUID().slice(0, 4)}`
    const response = await this.request.post(`${env.upstream}/_e2e/advisories`, {
      data: {
        id,
        package: versions[0]!.name,
        versions: versions.map((v) => v.version),
        severity: spec.severity ?? 'CRITICAL',
        summary: spec.summary ?? `Remote code execution in ${versions[0]!.name}`,
        aliases: spec.cve ? [spec.cve] : [],
        knownExploited: spec.knownExploited ?? false,
        epss: spec.epss,
        fixed: spec.fixed,
      },
    })
    if (!response.ok()) throw new Error(`The upstream double refused advisory ${id}: ${response.status()}`)
    return id
  }
}

/** A package-lock.json (v3) whose direct dependencies are exactly these versions, as npm would write it. */
export function lockfile(project: string, versions: Published[]): string {
  const packages: Record<string, unknown> = {
    '': { name: project, version: '1.0.0', dependencies: Object.fromEntries(versions.map((v) => [v.name, v.version])) },
  }
  for (const v of versions) {
    packages[`node_modules/${v.name}`] = { version: v.version, resolved: v.resolved, integrity: v.integrity, license: 'MIT' }
  }
  return JSON.stringify({ name: project, version: '1.0.0', lockfileVersion: 3, requires: true, packages }, null, 2)
}

/** A requirements.txt as pip-compile --generate-hashes writes it, with every release a direct dependency. */
export function requirements(releases: PythonRelease[]): string {
  const lines = ['#', '# This file is autogenerated by pip-compile', '#', '--index-url https://pypi.org/simple/', '']
  for (const r of releases) {
    lines.push(`${r.name}==${r.version} \\`, `    --hash=sha256:${r.sha256}`, '    # via -r requirements.in')
  }
  return lines.join('\n') + '\n'
}

/** A Dockerfile that builds on these images, each pinned by digest: what a team asks for. */
export function dockerfile(images: Image[]): string {
  return images.map((image, i) => `FROM ${image.ref} AS stage${i}`).join('\n') + '\nCMD ["/hello"]\n'
}

/** What a Maven build downloaded, as flock asks for it: the poms in a fresh local repository (find . -name '*.pom'). */
export function mavenInventory(releases: MavenRelease[]): string {
  return releases.map((r) => `./${r.path(`${r.artifact}-${r.version}.pom`)}`).join('\n') + '\n'
}
