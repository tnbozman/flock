<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import Button from 'primevue/button'
import Message from 'primevue/message'
import FlockMark from '../components/FlockMark.vue'
import type { SignInProvider } from '../api/types'
import { loadProviders, session } from '../auth/useAuth'

const route = useRoute()
const providers = ref<SignInProvider[]>([])
const loading = ref(true)
const error = ref<string | null>(null)
const starting = ref<string | null>(null)

const icons: Record<SignInProvider['kind'], string> = {
  entra: 'pi pi-microsoft',
  keycloak: 'pi pi-key',
  oidc: 'pi pi-sign-in',
}

onMounted(async () => {
  try {
    providers.value = await loadProviders()
  } catch {
    error.value = "flock can't reach its sign-in settings right now. Try again in a moment."
  } finally {
    loading.value = false
  }
})

async function signIn(provider: SignInProvider) {
  starting.value = provider.name
  error.value = null
  try {
    const returnTo = typeof route.query.returnTo === 'string' ? route.query.returnTo : '/'
    await session.signIn(provider.name, returnTo)
  } catch {
    error.value = `${provider.displayName} didn't respond. Check that it's reachable and try again.`
    starting.value = null
  }
}
</script>

<template>
  <main class="grid min-h-screen place-items-center px-4">
    <section class="w-full max-w-sm space-y-8">
      <header class="space-y-3 text-center">
        <FlockMark class="justify-center" />
        <h1 class="text-2xl font-semibold">Your approved herd</h1>
        <p class="text-surface-600 dark:text-surface-300">
          Sign in to see which packages are in the flock, ask for new ones, and look after the sick pen.
        </p>
      </header>

      <Message v-if="error" severity="error" :closable="false">{{ error }}</Message>

      <div v-if="loading" class="text-center text-surface-500" aria-live="polite">Finding sign-in options…</div>
      <div v-else-if="providers.length" class="space-y-3">
        <Button
          v-for="provider in providers"
          :key="provider.name"
          :label="`Sign in with ${provider.displayName}`"
          :icon="icons[provider.kind]"
          :loading="starting === provider.name"
          :disabled="starting !== null"
          class="w-full"
          :data-provider="provider.name"
          @click="signIn(provider)"
        />
      </div>
      <Message v-else-if="!error" severity="warn" :closable="false">
        No identity providers are set up yet. An administrator adds one under
        <code>Identity:Providers</code>; see docs/identity.md.
      </Message>
    </section>
  </main>
</template>
