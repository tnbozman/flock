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
