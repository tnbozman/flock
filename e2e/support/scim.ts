import { expect, type APIRequestContext } from '@playwright/test'
import { env } from './env'

const scimJson = 'application/scim+json'

/**
 * An identity provider's SCIM client, shaped like Entra ID's provisioning service: it creates people
 * and groups at flock's /scim/v2 with a provisioning token. In the e2e stack it provisions made-up
 * people, never the realm's test people, so the teams it makes don't change anyone else's journey.
 */
export class ScimClient {
  constructor(
    private readonly request: APIRequestContext,
    private readonly token: string,
  ) {}

  private async send(method: 'GET' | 'POST' | 'PATCH' | 'DELETE', path: string, body?: unknown) {
    return this.request.fetch(`${env.flock}/scim/v2${path}`, {
      method,
      headers: { Authorization: `Bearer ${this.token}`, Accept: scimJson, ...(body ? { 'Content-Type': scimJson } : {}) },
      data: body ? JSON.stringify(body) : undefined,
    })
  }

  /** Provisions a person and returns their SCIM id. `subject` is their id at the sign-in provider. */
  async person(userName: string, displayName: string, subject: string): Promise<string> {
    const response = await this.send('POST', '/Users', {
      schemas: ['urn:ietf:params:scim:schemas:core:2.0:User'],
      userName,
      externalId: subject,
      active: true,
      displayName,
      emails: [{ primary: true, type: 'work', value: userName }],
    })
    expect(response.status(), await response.text()).toBe(201)
    return ((await response.json()) as { id: string }).id
  }

  /** Provisions a group with these people and returns its SCIM id (flock's team id). */
  async group(displayName: string, members: string[]): Promise<string> {
    const response = await this.send('POST', '/Groups', {
      schemas: ['urn:ietf:params:scim:schemas:core:2.0:Group'],
      displayName,
      members: members.map((value) => ({ value })),
    })
    expect(response.status(), await response.text()).toBe(201)
    return ((await response.json()) as { id: string }).id
  }

  /** Entra's way of turning someone off: a PATCH that sets active to "False". */
  async deactivate(id: string) {
    const response = await this.send('PATCH', `/Users/${id}`, {
      schemas: ['urn:ietf:params:scim:api:messages:2.0:PatchOp'],
      Operations: [{ op: 'Replace', path: 'active', value: 'False' }],
    })
    expect(response.status(), await response.text()).toBe(200)
  }

  /** The status a call gets, for checking refusals. */
  async statusOf(path: string): Promise<number> {
    return (await this.send('GET', path)).status()
  }
}
