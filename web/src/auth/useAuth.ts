import { computed, ref } from 'vue'
import { ApiError, createApi } from '../api/client'
import type { Permission, SignInProvider, UserProfile } from '../api/types'
import { SignInSession } from './session'

let providerList: Promise<SignInProvider[]> | undefined

/** The sign-in options, fetched once. Public: no token needed. */
export function loadProviders(): Promise<SignInProvider[]> {
  providerList ??= fetch('/api/v1/auth/providers', { headers: { Accept: 'application/json' } }).then((r) => {
    if (!r.ok) throw new ApiError(r.status, 'Sign-in options are unavailable')
    return r.json() as Promise<SignInProvider[]>
  })
  providerList.catch(() => (providerList = undefined))
  return providerList
}

/** Forgets the cached sign-in options, so the next call fetches them again. */
export function forgetProviders(): void {
  providerList = undefined
}

export const session = new SignInSession(loadProviders)
export const api = createApi(() => session.accessToken())

const profile = ref<UserProfile | null>(null)

/** The signed-in person, shared across the app. */
export function useAuth() {
  return {
    profile,
    roles: computed(() => profile.value?.roles ?? []),
    permissions: computed(() => profile.value?.permissions ?? []),
    can: (permission: Permission) => (profile.value?.permissions ?? []).includes(permission),
    hasAnyRole: computed(() => (profile.value?.roles.length ?? 0) > 0),
    /** Loads the profile when there's a token; null when nobody is signed in. */
    async refresh(): Promise<UserProfile | null> {
      if (!(await session.accessToken())) return (profile.value = null)
      try {
        return (profile.value = await api.get<UserProfile>('/api/v1/me'))
      } catch (error) {
        if (error instanceof ApiError && error.status === 401) return (profile.value = null)
        throw error
      }
    },
    async signOut() {
      profile.value = null
      await session.signOut()
    },
  }
}
