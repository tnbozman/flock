<script setup lang="ts">
import { computed, ref } from 'vue'
import Button from 'primevue/button'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Tag from 'primevue/tag'
import { ApiError } from '../api/client'
import type { PackageStatus } from '../api/types'
import { api, useAuth } from '../auth/useAuth'
import { looksLikePurl, packageStates } from '../packageStates'
import { ago } from '../requests'

const auth = useAuth()
const firstName = computed(() => auth.profile.value?.displayName.split(/\s+/)[0] ?? '')
const overage = computed(() => auth.profile.value?.warnings.includes('identity.groups-overage') ?? false)

const canRequest = computed(() => auth.permissions.value.includes('flock.request'))

const purl = ref('')
const checking = ref(false)
const result = ref<PackageStatus | null>(null)
const problem = ref<string | null>(null)

async function check() {
  if (!looksLikePurl(purl.value)) {
    problem.value = 'Use a package URL with a version, like pkg:npm/left-pad@1.3.0 or pkg:pypi/requests@2.32.3.'
    result.value = null
    return
  }

  checking.value = true
  problem.value = null
  try {
    result.value = await api.get<PackageStatus>(`/api/v1/status?purl=${encodeURIComponent(purl.value.trim())}`)
  } catch (error) {
    result.value = null
    problem.value =
      error instanceof ApiError
        ? `${error.message}${error.traceId ? ` (trace ${error.traceId})` : ''}`
        : 'flock could not be reached.'
  } finally {
    checking.value = false
  }
}
</script>

<template>
  <div class="space-y-8">
    <header class="space-y-2">
      <h1 class="text-2xl font-semibold" data-test="greeting">Good to see you, {{ firstName }}</h1>
      <p class="text-surface-600 dark:text-surface-300">
        flock keeps your dependencies counted, penned and checked. Every package your teams install comes through
        its gate.
      </p>
    </header>

    <Message v-if="!auth.hasAnyRole.value" severity="info" :closable="false" data-test="no-role">
      You're signed in, but you don't have a flock role yet, so there's nothing to show. Ask whoever runs flock to give
      you <code>flock.reader</code> to see the flock, or <code>flock.developer</code> to ask for packages.
    </Message>

    <Message v-if="overage" severity="warn" :closable="false">
      Microsoft Entra ID left your groups out of your sign-in because you're in a lot of them, so group-based roles
      couldn't be applied. Ask your administrator to grant flock roles as app roles instead.
    </Message>

    <section
      v-if="auth.hasAnyRole.value"
      class="space-y-4 rounded-xl border border-surface-200 bg-surface-0 p-5 dark:border-surface-800 dark:bg-surface-900"
      aria-labelledby="check-heading"
    >
      <div>
        <h2 id="check-heading" class="font-semibold">Is it in the flock?</h2>
        <p class="text-sm text-surface-500">Check any package version before you add it to a project.</p>
      </div>
      <form class="flex flex-col gap-2 sm:flex-row" @submit.prevent="check">
        <label for="purl" class="sr-only">Package URL</label>
        <InputText id="purl" v-model="purl" placeholder="pkg:npm/left-pad@1.3.0" class="flex-1 font-mono" autocomplete="off" />
        <Button type="submit" label="Check" icon="pi pi-search" :loading="checking" />
      </form>
      <Message v-if="problem" severity="error" :closable="false">{{ problem }}</Message>
      <div v-if="result" class="flex flex-wrap items-center gap-3" aria-live="polite" data-test="result">
        <Tag :severity="packageStates[result.state].severity" :icon="packageStates[result.state].icon" :value="packageStates[result.state].label" data-test="state" />
        <span class="font-mono text-sm">{{ result.purl }}</span>
        <span class="text-sm text-surface-500">{{ packageStates[result.state].story }}</span>
        <p v-if="result.reason" class="w-full text-sm text-surface-600 dark:text-surface-300">{{ result.reason }}</p>
        <p v-if="result.decision" class="w-full text-xs text-surface-500" data-test="decision">
          Decided by {{ result.decision.by }} {{ ago(result.decision.at) }}<RouterLink
            v-if="result.decision.requestId"
            :to="`/requests/${result.decision.requestId}`"
            class="ml-1 underline"
            >on this request</RouterLink
          >
        </p>
        <div v-if="result.alternatives.length" class="w-full text-sm" data-test="alternatives">
          Use instead:
          <button
            v-for="alternative in result.alternatives"
            :key="alternative"
            type="button"
            class="ml-2 font-mono text-primary-700 underline dark:text-primary-300"
            @click="purl = alternative; check()"
          >
            {{ alternative }}
          </button>
        </div>
        <p v-if="result.newerVersionsHeldBack.length" class="w-full text-sm text-surface-600 dark:text-surface-300" data-test="held-back">
          Newer versions held back:
          <span v-for="held in result.newerVersionsHeldBack" :key="held.version" class="ml-1 font-mono">{{ held.version }} ({{ packageStates[held.state].label.toLowerCase() }})</span>
        </p>
        <p v-if="result.pendingRequestId" class="w-full text-sm" data-test="pending">
          <RouterLink :to="`/requests/${result.pendingRequestId}`" class="underline">A request for it is waiting for review.</RouterLink>
        </p>
        <p v-else-if="result.state === 'Unknown' && canRequest" class="w-full text-sm">
          <RouterLink to="/requests" class="underline">Ask for it with your project's lockfile.</RouterLink>
        </p>
      </div>
    </section>

    <section aria-labelledby="roles-heading" class="space-y-2">
      <h2 id="roles-heading" class="text-sm font-medium text-surface-500">Your roles</h2>
      <div class="flex flex-wrap gap-2" data-test="roles">
        <Tag v-for="role in auth.roles.value" :key="role" :value="role" severity="secondary" />
        <span v-if="!auth.hasAnyRole.value" class="text-sm text-surface-500">None yet</span>
      </div>
    </section>
  </div>
</template>
