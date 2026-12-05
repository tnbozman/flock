import { expect, type APIRequestContext } from '@playwright/test'
import type { Assessment, CreatedAccessToken, Inbox, Note, PackageStatus, RequestDetail, ScanResult } from '../../web/src/api/types'
import { env } from './env'
import type { Person } from './people'

/** A person's access token from Keycloak, as the web app would get one (password grant, development realm only). */
export async function tokenFor(request: APIRequestContext, person: Person): Promise<string> {
  const response = await request.post(`${env.keycloak}/realms/flock/protocol/openid-connect/token`, {
    form: { grant_type: 'password', client_id: 'flock-web', scope: 'openid', username: person.username, password: person.username },
  })
  expect(response.ok(), `${person.username} should get a token from Keycloak`).toBeTruthy()
  return ((await response.json()) as { access_token: string }).access_token
}

/**
 * The flock API as one person. Journeys use it to set the scene (seed) and to check what the
 * browser can't see, never to do the step the journey is about: that happens in the browser.
 */
export class FlockApi {
  private constructor(
    private readonly request: APIRequestContext,
    readonly person: Person,
    private readonly token: string,
  ) {}

  static async as(request: APIRequestContext, person: Person): Promise<FlockApi> {
    return new FlockApi(request, person, await tokenFor(request, person))
  }

  private headers(token = this.token) {
    return { Authorization: `Bearer ${token}`, Accept: 'application/json' }
  }

  private async send<T>(method: 'GET' | 'POST' | 'DELETE', path: string, data?: unknown, want = [200, 201, 204]): Promise<T> {
    const response = await this.request.fetch(`${env.flock}${path}`, { method, headers: this.headers(), data })
    if (!want.includes(response.status())) {
      throw new Error(`${this.person.username}: ${method} ${path} answered ${response.status()}: ${await response.text()}`)
    }
    return response.status() === 204 ? (undefined as T) : ((await response.json()) as T)
  }

  submit(project: string, lockfile: string, justification = 'Journey test: set the scene.', ecosystem: 'npm' | 'pypi' | 'nuget' | 'oci' | 'maven' = 'npm'): Promise<RequestDetail> {
    return this.send('POST', '/api/v1/requests', { ecosystem, project, justification, lockfile })
  }

  detail(id: string): Promise<RequestDetail> {
    return this.send('GET', `/api/v1/requests/${id}`)
  }

  approve(id: string, reason = 'Approved to set the scene.'): Promise<RequestDetail> {
    return this.send('POST', `/api/v1/review/${id}/approve`, { reason })
  }

  reject(id: string, reason: string, alternative?: string): Promise<RequestDetail> {
    return this.send('POST', `/api/v1/review/${id}/reject`, { reason, alternative })
  }

  status(purl: string): Promise<PackageStatus> {
    return this.send('GET', `/api/v1/status?purl=${encodeURIComponent(purl)}`)
  }

  assess(purl: string, advisoryIds: string[], rationale: string, days = 30): Promise<Assessment> {
    return this.send('POST', '/api/v1/assessments', { purl, advisoryIds, rationale, days })
  }

  scan(): Promise<ScanResult> {
    return this.send('POST', '/api/v1/advisories/scan')
  }

  notifications(): Promise<Inbox> {
    return this.send('GET', '/api/v1/notifications')
  }

  /** The notes people and agents added to a request, oldest first. */
  notes(requestId: string): Promise<Note[]> {
    return this.send('GET', `/api/v1/notes?request=${requestId}`)
  }

  /** The notes on a package version, such as an agent's draft risk assessment. */
  versionNotes(purl: string): Promise<Note[]> {
    return this.send('GET', `/api/v1/notes?purl=${encodeURIComponent(purl)}`)
  }

  createToken(name: string, days = 1): Promise<CreatedAccessToken> {
    return this.send('POST', '/api/v1/tokens', { name, days })
  }

  /** A token for a team, such as one for its CI. Team members and admins may make one. */
  createTeamToken(teamId: string, name: string, days = 1): Promise<CreatedAccessToken> {
    return this.send('POST', `/api/v1/teams/${teamId}/tokens`, { name, days })
  }

  /** The HTTP status this person gets for a call, for checking refusals. */
  async statusOf(method: 'GET' | 'POST', path: string, data?: unknown): Promise<number> {
    return (await this.request.fetch(`${env.flock}${path}`, { method, headers: this.headers(), data })).status()
  }
}

/** The HTTP status for a gate or API call made with a raw token, such as a personal access token. */
export async function statusWithToken(request: APIRequestContext, token: string, path: string): Promise<number> {
  return (await request.get(`${env.flock}${path}`, { headers: { Authorization: `Bearer ${token}` } })).status()
}

/** A call made with a raw token, as an agent makes it: answers the status and body. */
export async function fetchWithToken(request: APIRequestContext, token: string, method: 'GET' | 'POST', path: string, data?: unknown) {
  const response = await request.fetch(`${env.flock}${path}`, { method, headers: { Authorization: `Bearer ${token}`, Accept: 'application/json' }, data })
  return { status: response.status(), body: await response.text() }
}

/** A gate download as pip and uv make it: the personal access token as the Basic password. */
export async function downloadWithBasicToken(request: APIRequestContext, token: string, path: string) {
  const basic = Buffer.from(`__token__:${token}`).toString('base64')
  return request.get(`${env.flock}${path}`, { headers: { Authorization: `Basic ${basic}` }, maxRedirects: 0 })
}
