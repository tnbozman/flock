import { UserManager, WebStorageStateStore, type UserManagerSettings } from 'oidc-client-ts'
import type { SignInProvider } from '../api/types'

const providerKey = 'flock.provider'

/** OIDC settings for one provider: authorization code with PKCE, tokens kept in this tab only. */
export function settingsFor(provider: SignInProvider, origin: string, storage: Storage = sessionStorage): UserManagerSettings {
  return {
    authority: provider.authority,
    client_id: provider.clientId,
    redirect_uri: `${origin}/auth/callback`,
    post_logout_redirect_uri: `${origin}/signin`,
    response_type: 'code',
    scope: provider.scopes.join(' '),
    userStore: new WebStorageStateStore({ store: storage, prefix: `flock.${provider.name}.` }),
    stateStore: new WebStorageStateStore({ store: storage, prefix: `flock.${provider.name}.state.` }),
    automaticSilentRenew: true,
    monitorSession: false,
    loadUserInfo: false,
  }
}

/** Sign-in with whichever provider the person picked. Holds no tokens itself. */
export class SignInSession {
  private managers = new Map<string, UserManager>()

  constructor(
    private readonly providers: () => Promise<SignInProvider[]>,
    private readonly origin = window.location.origin,
    private readonly storage: Storage = sessionStorage,
    private readonly createManager: (settings: UserManagerSettings) => UserManager = (settings) => new UserManager(settings),
  ) {}

  private async manager(name: string | null): Promise<UserManager | null> {
    if (!name) return null
    const existing = this.managers.get(name)
    if (existing) return existing
    const provider = (await this.providers()).find((p) => p.name === name)
    if (!provider) return null
    const manager = this.createManager(settingsFor(provider, this.origin, this.storage))
    this.managers.set(name, manager)
    return manager
  }

  private current() {
    return this.manager(this.storage.getItem(providerKey))
  }

  async signIn(provider: string, returnTo = '/'): Promise<void> {
    this.storage.setItem(providerKey, provider)
    const manager = await this.manager(provider)
    if (!manager) throw new Error(`Unknown sign-in provider ${provider}`)
    await manager.signinRedirect({ state: { returnTo } })
  }

  /** Finishes the redirect back from the provider; returns where the person was heading. */
  async completeSignIn(url = window.location.href): Promise<string> {
    const manager = await this.current()
    if (!manager) throw new Error('No sign-in was started in this tab.')
    const user = await manager.signinRedirectCallback(url)
    const state = user.state as { returnTo?: string } | undefined
    return state?.returnTo?.startsWith('/') ? state.returnTo : '/'
  }

  async accessToken(): Promise<string | null> {
    const user = await (await this.current())?.getUser()
    return user && !user.expired ? user.access_token : null
  }

  async signOut(): Promise<void> {
    const manager = await this.current()
    this.storage.removeItem(providerKey)
    if (!manager) return
    // The ID token tells the provider who is leaving, so it ends the session at once rather than asking
    // "log out?". signoutRedirect forgets the user itself; forgetting them first would lose the token.
    const user = await manager.getUser()
    try {
      await manager.signoutRedirect({ id_token_hint: user?.id_token })
    } catch {
      await manager.removeUser()
      window.location.assign('/signin')
    }
  }
}
