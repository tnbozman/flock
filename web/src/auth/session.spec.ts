import { describe, expect, it } from 'vitest'
import type { UserManager } from 'oidc-client-ts'
import { SignInSession, settingsFor } from './session'
import type { SignInProvider } from '../api/types'

const entra: SignInProvider = {
  name: 'entra',
  displayName: 'Microsoft Entra ID',
  kind: 'entra',
  authority: 'https://login.microsoftonline.com/11111111-1111-1111-1111-111111111111/v2.0',
  clientId: '22222222-2222-2222-2222-222222222222',
  scopes: ['openid', 'profile', 'email', 'api://22222222-2222-2222-2222-222222222222/access_as_user'],
}

describe('OIDC settings', () => {
  it('use the authorization code flow back to the callback route', () => {
    const settings = settingsFor(entra, 'https://flock.example.com', sessionStorage)

    expect(settings.response_type).toBe('code')
    expect(settings.authority).toBe(entra.authority)
    expect(settings.client_id).toBe(entra.clientId)
    expect(settings.redirect_uri).toBe('https://flock.example.com/auth/callback')
    expect(settings.scope).toBe('openid profile email api://22222222-2222-2222-2222-222222222222/access_as_user')
  })

  it('keep tokens in this tab, not across the browser', () => {
    const settings = settingsFor(entra, 'https://flock.example.com', sessionStorage)

    expect(settings.userStore).toBeDefined()
    expect(settings.monitorSession).toBe(false)
  })
})

describe('signing out', () => {
  it("hands the provider the ID token, so it ends the session at once instead of asking 'log out?'", async () => {
    const calls: string[] = []
    const fake = {
      getUser: async () => ({ id_token: 'the-id-token', expired: false }),
      removeUser: async () => void calls.push('removeUser'),
      signoutRedirect: async (args?: { id_token_hint?: string }) => void calls.push(`signoutRedirect:${args?.id_token_hint}`),
    }
    sessionStorage.setItem('flock.provider', 'entra')
    const session = new SignInSession(async () => [entra], 'https://flock.example.com', sessionStorage, () => fake as unknown as UserManager)

    await session.signOut()

    expect(calls).toEqual(['signoutRedirect:the-id-token'])
    expect(sessionStorage.getItem('flock.provider')).toBeNull()
  })
})
