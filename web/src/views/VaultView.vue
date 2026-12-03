<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import Button from 'primevue/button'
import InputNumber from 'primevue/inputnumber'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Tag from 'primevue/tag'
import { describeError } from '../api/client'
import type { CreatedProvisioningToken, ProvisioningToken } from '../api/types'
import { api } from '../auth/useAuth'
import { ago } from '../requests'

const tokens = ref<ProvisioningToken[]>([])
const name = ref('')
const days = ref(365)
const created = ref<CreatedProvisioningToken | null>(null)
const copied = ref(false)
const busy = ref(false)
const problem = ref<string | null>(null)

const endpoint = computed(() => (created.value ? `${window.location.origin}${created.value.scimEndpoint}` : ''))

function standing(token: ProvisioningToken): { label: string; severity: 'success' | 'secondary' | 'danger' } {
  if (token.revokedAt) return { label: 'Revoked', severity: 'danger' }
  if (new Date(token.expiresAt) <= new Date()) return { label: 'Expired', severity: 'secondary' }
  return { label: 'Active', severity: 'success' }
}

async function load() {
  try {
    tokens.value = await api.get<ProvisioningToken[]>('/api/v1/provisioning/tokens')
  } catch (error) {
    problem.value = describeError(error)
  }
}

async function create() {
  busy.value = true
  problem.value = null
  copied.value = false
  try {
    created.value = await api.post<CreatedProvisioningToken>('/api/v1/provisioning/tokens', {
      name: name.value.trim() || 'Identity provider',
      days: days.value,
    })
    name.value = ''
    await load()
  } catch (error) {
    problem.value = describeError(error)
  } finally {
    busy.value = false
  }
}

async function revoke(token: ProvisioningToken) {
  problem.value = null
  try {
    await api.delete(`/api/v1/provisioning/tokens/${token.id}`)
    if (created.value?.id === token.id) created.value = null
    await load()
  } catch (error) {
    problem.value = describeError(error)
  }
}

async function copy() {
  if (!created.value) return
  try {
    await navigator.clipboard.writeText(created.value.token)
    copied.value = true
  } catch {
    copied.value = false
  }
}

onMounted(load)
</script>

<template>
  <div class="space-y-8">
    <header class="space-y-1">
      <p class="text-sm font-medium text-primary-700 dark:text-primary-100">The shepherd’s keys</p>
      <h1 class="text-2xl font-semibold">Keys and vaults</h1>
      <p class="text-surface-600 dark:text-surface-300">
        Provisioning tokens let your identity provider's SCIM client create people and teams in flock. They can't sign in, install
        packages or call anything but SCIM, and only super admins can see them.
      </p>
    </header>

    <form class="flex flex-col gap-3 sm:flex-row sm:items-end" @submit.prevent="create">
      <div class="flex-1 space-y-1">
        <label for="provisioning-name" class="text-sm font-medium">Name</label>
        <InputText id="provisioning-name" v-model="name" placeholder="Entra ID enterprise app" class="w-full" autocomplete="off" />
      </div>
      <div class="space-y-1">
        <label for="provisioning-days" class="text-sm font-medium">Days</label>
        <InputNumber input-id="provisioning-days" v-model="days" :min="1" :max="730" show-buttons class="w-36" />
      </div>
      <Button type="submit" label="Create provisioning token" icon="pi pi-lock" :loading="busy" />
    </form>

    <Message v-if="problem" severity="error" :closable="false" data-test="problem">{{ problem }}</Message>

    <section v-if="created" class="space-y-3 rounded-xl border border-primary-300 bg-primary-50 p-4 dark:border-primary-700 dark:bg-primary-950" data-test="created">
      <p class="font-medium">Copy the token now. flock keeps only its hash, so it won't be shown again.</p>
      <div class="flex flex-wrap items-center gap-2">
        <code class="break-all rounded bg-surface-0 px-2 py-1 text-sm dark:bg-surface-900" data-test="token">{{ created.token }}</code>
        <Button :label="copied ? 'Copied' : 'Copy'" :icon="copied ? 'pi pi-check' : 'pi pi-copy'" size="small" outlined @click="copy" />
      </div>
      <p class="text-sm">
        In your identity provider's provisioning settings, set the tenant URL to
        <code class="text-xs" data-test="endpoint">{{ endpoint }}</code> and the secret token to this value.
      </p>
      <Button label="Done" text size="small" @click="created = null" />
    </section>

    <section class="space-y-3" aria-labelledby="provisioning-tokens-heading">
      <h2 id="provisioning-tokens-heading" class="font-semibold">Provisioning tokens</h2>
      <p v-if="!tokens.length" class="text-sm text-surface-500" data-test="none">None yet.</p>
      <ul class="divide-y divide-surface-100 rounded-xl border border-surface-200 dark:divide-surface-800 dark:border-surface-800" data-test="tokens">
        <li v-for="token in tokens" :key="token.id" class="flex flex-wrap items-center gap-3 px-4 py-3" data-test="token-row" :data-name="token.name">
          <span class="flex-1">
            <span class="block font-medium">{{ token.name }}</span>
            <span class="block text-xs text-surface-500">
              <code>{{ token.prefix }}…</code> · made by {{ token.createdBy }} {{ ago(token.createdAt) }} · expires
              {{ new Date(token.expiresAt).toLocaleDateString() }}
              <template v-if="token.lastUsedAt"> · used {{ ago(token.lastUsedAt) }}</template>
            </span>
          </span>
          <Tag :severity="standing(token).severity" :value="standing(token).label" />
          <Button
            v-if="standing(token).label === 'Active'"
            label="Revoke"
            severity="danger"
            text
            size="small"
            :aria-label="`Revoke ${token.name}`"
            @click="revoke(token)"
          />
        </li>
      </ul>
    </section>
  </div>
</template>
