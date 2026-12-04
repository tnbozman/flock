<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import InputNumber from 'primevue/inputnumber'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Select from 'primevue/select'
import Tag from 'primevue/tag'
import { describeError } from '../api/client'
import type { AccessToken, CreatedAccessToken, TeamRef } from '../api/types'
import { api, useAuth } from '../auth/useAuth'
import { ago } from '../requests'

/** Tokens a team owns, such as one for its CI. They read the flock as the team, not as a person. */
const props = defineProps<{ teams: TeamRef[] }>()

const teamId = ref<string>(props.teams[0]!.id)
const team = computed(() => props.teams.find((t) => t.id === teamId.value)!)
const tokens = ref<AccessToken[]>([])
const name = ref('')
const days = ref(90)
const created = ref<CreatedAccessToken | null>(null)
const busy = ref(false)
const problem = ref<string | null>(null)
const agent = ref(false)
/** A team's agent (such as the flock agent) is set up by its lead; it reads, asks for packages and adds notes, never decides. */
const lead = computed(() => useAuth().roles.value.includes('flock.team-lead'))

function active(token: AccessToken) {
  return !token.revokedAt && new Date(token.expiresAt) > new Date()
}

async function load() {
  problem.value = null
  try {
    tokens.value = await api.get<AccessToken[]>(`/api/v1/teams/${teamId.value}/tokens`)
  } catch (error) {
    problem.value = describeError(error)
  }
}

async function create() {
  busy.value = true
  problem.value = null
  try {
    created.value = agent.value
      ? await api.post<CreatedAccessToken>(`/api/v1/teams/${teamId.value}/tokens`, {
          name: name.value.trim() || 'flock agent',
          days: days.value,
          agent: true,
          scopes: ['request', 'note'],
        })
      : await api.post<CreatedAccessToken>(`/api/v1/teams/${teamId.value}/tokens`, { name: name.value.trim() || 'CI', days: days.value })
    name.value = ''
    agent.value = false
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
    await api.delete(`/api/v1/teams/${teamId.value}/tokens/${token.id}`)
    if (created.value?.id === token.id) created.value = null
    await load()
  } catch (error) {
    problem.value = describeError(error)
  }
}

watch(teamId, () => {
  created.value = null
  void load()
})
onMounted(load)
</script>

<template>
  <section class="space-y-3" aria-labelledby="team-tokens-heading" data-test="team-tokens">
    <div class="flex flex-wrap items-center justify-between gap-3">
      <h2 id="team-tokens-heading" class="font-semibold">Team tokens for {{ team.name }}</h2>
      <Select
        v-if="teams.length > 1"
        v-model="teamId"
        :options="teams"
        option-label="name"
        option-value="id"
        aria-label="Team"
        class="w-56"
        data-test="token-team"
      />
    </div>
    <p class="text-sm text-surface-500">
      For your team's CI. A team token installs only what's in the flock, belongs to the team rather than to you, and keeps working when
      someone leaves.
    </p>
    <form class="flex flex-col gap-3 sm:flex-row sm:items-end" @submit.prevent="create">
      <div class="flex-1 space-y-1">
        <label for="team-token-name" class="text-sm font-medium">Name</label>
        <InputText id="team-token-name" v-model="name" placeholder="CI" class="w-full" autocomplete="off" />
      </div>
      <div class="space-y-1">
        <label for="team-token-days" class="text-sm font-medium">Days</label>
        <InputNumber input-id="team-token-days" v-model="days" :min="1" :max="90" show-buttons class="w-36" />
      </div>
      <Button type="submit" label="Create team token" icon="pi pi-users" :loading="busy" />
    </form>
    <div v-if="lead" class="flex items-center gap-2">
      <Checkbox v-model="agent" input-id="team-token-agent" binary />
      <label for="team-token-agent" class="text-sm">For the team's agent: it reads, asks for packages and adds notes, and never decides</label>
    </div>
    <Message v-if="problem" severity="error" :closable="false">{{ problem }}</Message>
    <div v-if="created" class="space-y-2 rounded-xl border border-primary-300 bg-primary-50 p-4 dark:border-primary-700 dark:bg-primary-950" data-test="team-created">
      <p class="font-medium">Copy the token into your CI's secrets now. It won't be shown again.</p>
      <code class="break-all rounded bg-surface-0 px-2 py-1 text-sm dark:bg-surface-900" data-test="team-token">{{ created.token }}</code>
      <div><Button label="Done" text size="small" @click="created = null" /></div>
    </div>
    <p v-if="!tokens.length" class="text-sm text-surface-500" data-test="team-none">None yet.</p>
    <ul class="divide-y divide-surface-100 rounded-xl border border-surface-200 dark:divide-surface-800 dark:border-surface-800" data-test="team-token-list">
      <li v-for="token in tokens" :key="token.id" class="flex flex-wrap items-center gap-3 px-4 py-3" data-test="team-token-row" :data-name="token.name">
        <span class="flex-1">
          <span class="block font-medium">{{ token.name }}</span>
          <span class="block text-xs text-surface-500">
            <code>{{ token.prefix }}…</code> · made {{ ago(token.createdAt) }} · expires {{ new Date(token.expiresAt).toLocaleDateString() }}
          </span>
        </span>
        <Tag v-if="token.agent" severity="info" icon="pi pi-sparkles" value="Agent" />
        <Tag :severity="active(token) ? 'success' : 'secondary'" :value="active(token) ? 'Active' : token.revokedAt ? 'Revoked' : 'Expired'" />
        <Button
          v-if="active(token)"
          label="Revoke"
          severity="danger"
          text
          size="small"
          :aria-label="`Revoke team token ${token.name}`"
          @click="revoke(token)"
        />
      </li>
    </ul>
  </section>
</template>
