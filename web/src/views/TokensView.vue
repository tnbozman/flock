<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import InputNumber from 'primevue/inputnumber'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Tag from 'primevue/tag'
import { describeError } from '../api/client'
import type { AccessToken, AgentScope, CreatedAccessToken } from '../api/types'
import { api, useAuth } from '../auth/useAuth'
import TeamTokens from '../components/TeamTokens.vue'
import { ago } from '../requests'

const auth = useAuth()
const teams = computed(() => auth.profile.value?.teams ?? [])
const tokens = ref<AccessToken[]>([])
const name = ref('')
const days = ref(30)
const created = ref<CreatedAccessToken | null>(null)
const copied = ref(false)
const busy = ref(false)
const problem = ref<string | null>(null)
const agent = ref(false)
const scopes = ref<AgentScope[]>([])

const registry = computed(() => `${window.location.host}/npm/`)
const mcp = computed(() => `${window.location.origin}/mcp`)

/** The scopes this person may give an agent: what they can do themselves, never more. Read is always given. */
const offered = computed(() =>
  [
    { scope: 'request' as const, label: 'Ask for packages', needs: 'flock.request' as const },
    { scope: 'note' as const, label: 'Add notes', needs: 'flock.note' as const },
  ].filter((o) => auth.can(o.needs)),
)

function describeScopes(token: { scopes?: AgentScope[] | null }) {
  const words: Record<AgentScope, string> = { read: 'reads', request: 'asks for packages', note: 'adds notes' }
  return (token.scopes ?? ['read']).map((s) => words[s]).join(', ')
}

function standing(token: AccessToken): { label: string; severity: 'success' | 'secondary' | 'danger' } {
  if (token.revokedAt) return { label: 'Revoked', severity: 'danger' }
  if (new Date(token.expiresAt) <= new Date()) return { label: 'Expired', severity: 'secondary' }
  return { label: 'Active', severity: 'success' }
}

async function load() {
  try {
    tokens.value = await api.get<AccessToken[]>('/api/v1/tokens')
  } catch (error) {
    problem.value = describeError(error)
  }
}

async function create() {
  busy.value = true
  problem.value = null
  copied.value = false
  try {
    created.value = agent.value
      ? await api.post<CreatedAccessToken>('/api/v1/tokens', { name: name.value.trim() || 'my assistant', days: days.value, agent: true, scopes: scopes.value })
      : await api.post<CreatedAccessToken>('/api/v1/tokens', { name: name.value.trim() || 'npm on my laptop', days: days.value })
    name.value = ''
    agent.value = false
    scopes.value = []
    await load()
  } catch (error) {
    problem.value = describeError(error)
  } finally {
    busy.value = false
  }
}

async function revoke(token: AccessToken) {
  problem.value = null
  try {
    await api.delete(`/api/v1/tokens/${token.id}`)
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
      <h1 class="text-2xl font-semibold">Access tokens</h1>
      <p class="text-surface-600 dark:text-surface-300">
        Keys to the gate for npm, pip and dotnet on your laptop. A token can only install what's in the flock, lasts at most 90 days, and stops working
        if you lose your flock role.
      </p>
    </header>

    <form class="flex flex-col gap-3 sm:flex-row sm:items-end" @submit.prevent="create">
      <div class="flex-1 space-y-1">
        <label for="token-name" class="text-sm font-medium">Name</label>
        <InputText id="token-name" v-model="name" placeholder="work laptop" class="w-full" autocomplete="off" />
      </div>
      <div class="space-y-1">
        <label for="token-days" class="text-sm font-medium">Days</label>
        <InputNumber input-id="token-days" v-model="days" :min="1" :max="90" show-buttons class="w-36" />
      </div>
      <Button type="submit" label="Create token" icon="pi pi-key" :loading="busy" />
    </form>
    <fieldset class="space-y-2 rounded-xl border border-surface-200 p-3 dark:border-surface-800" data-test="agent-options">
      <div class="flex items-center gap-2">
        <Checkbox v-model="agent" input-id="token-agent" binary />
        <label for="token-agent" class="text-sm font-medium">For an agent</label>
        <span class="text-xs text-surface-500">An assistant in your editor, Copilot Studio or the flock agent. It reads the flock through MCP and never approves, rejects or assesses.</span>
      </div>
      <div v-if="agent" class="flex flex-wrap gap-4 pl-7">
        <span class="text-sm text-surface-500">It reads, and may also:</span>
        <span v-for="option in offered" :key="option.scope" class="flex items-center gap-2">
          <Checkbox v-model="scopes" :input-id="`scope-${option.scope}`" :value="option.scope" />
          <label :for="`scope-${option.scope}`" class="text-sm">{{ option.label }}</label>
        </span>
      </div>
    </fieldset>

    <Message v-if="problem" severity="error" :closable="false">{{ problem }}</Message>

    <section v-if="created" class="space-y-3 rounded-xl border border-primary-300 bg-primary-50 p-4 dark:border-primary-700 dark:bg-primary-950" data-test="created">
      <p class="font-medium">Copy your token now. flock keeps only its hash, so it won't be shown again.</p>
      <div class="flex flex-wrap items-center gap-2">
        <code class="break-all rounded bg-surface-0 px-2 py-1 text-sm dark:bg-surface-900" data-test="token">{{ created.token }}</code>
        <Button :label="copied ? 'Copied' : 'Copy'" :icon="copied ? 'pi pi-check' : 'pi pi-copy'" size="small" outlined @click="copy" />
      </div>
      <template v-if="created.scopes">
        <p class="text-sm" data-test="agent-setup">Then give it to your assistant, for example in VS Code's <code>.vscode/mcp.json</code> (see docs/agents.md for Copilot Studio):</p>
        <pre class="overflow-x-auto rounded bg-surface-0 p-3 text-xs dark:bg-surface-900">{ "servers": { "flock": { "type": "http", "url": "{{ mcp }}",
  "headers": { "Authorization": "Bearer ${input:flock-token}" } } },
  "inputs": [{ "id": "flock-token", "type": "promptString", "password": true, "description": "flock agent token" }] }</pre>
      </template>
      <template v-else>
        <p class="text-sm">Then point npm at flock:</p>
        <pre class="overflow-x-auto rounded bg-surface-0 p-3 text-xs dark:bg-surface-900">npm config set registry https://{{ registry }}
npm config set //{{ registry }}:_authToken "{{ created.token }}"</pre>
      </template>
      <Button label="Done" text size="small" @click="created = null" />
    </section>

    <section class="space-y-3" aria-labelledby="tokens-heading">
      <h2 id="tokens-heading" class="font-semibold">Your tokens</h2>
      <p v-if="!tokens.length" class="text-sm text-surface-500" data-test="none">None yet.</p>
      <ul class="divide-y divide-surface-100 rounded-xl border border-surface-200 dark:divide-surface-800 dark:border-surface-800" data-test="tokens">
        <li v-for="token in tokens" :key="token.id" class="flex flex-wrap items-center gap-3 px-4 py-3" data-test="token-row" :data-name="token.name">
          <span class="flex-1">
            <span class="block font-medium">{{ token.name }}</span>
            <span class="block text-xs text-surface-500">
              <code>{{ token.prefix }}…</code> · made {{ ago(token.createdAt) }} · expires {{ new Date(token.expiresAt).toLocaleDateString() }}
              <template v-if="token.lastUsedAt"> · used {{ ago(token.lastUsedAt) }}</template>
            </span>
          </span>
          <Tag v-if="token.agent" severity="info" icon="pi pi-sparkles" value="Agent" :title="describeScopes(token)" data-test="agent-token" />
          <span v-if="token.agent" class="text-xs text-surface-500">{{ describeScopes(token) }}</span>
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

    <TeamTokens v-if="teams.length" :teams="teams" />
  </div>
</template>
