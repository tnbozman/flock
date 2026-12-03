<script setup lang="ts">
import { onMounted, ref } from 'vue'
import Message from 'primevue/message'
import Tag from 'primevue/tag'
import ToggleSwitch from 'primevue/toggleswitch'
import { describeError } from '../api/client'
import type { ProvisioningStatus, ReviewPolicy, TeamDetail, TeamSummary } from '../api/types'
import { api } from '../auth/useAuth'
import { ago } from '../requests'

const policy = ref<ReviewPolicy | null>(null)
const provisioning = ref<ProvisioningStatus | null>(null)
const teams = ref<TeamSummary[]>([])
const open = ref<TeamDetail | null>(null)
const saving = ref(false)
const saved = ref(false)
const problem = ref<string | null>(null)

async function load() {
  problem.value = null
  try {
    ;[policy.value, provisioning.value, teams.value] = await Promise.all([
      api.get<ReviewPolicy>('/api/v1/settings/review'),
      api.get<ProvisioningStatus>('/api/v1/provisioning'),
      api.get<TeamSummary[]>('/api/v1/teams'),
    ])
  } catch (error) {
    problem.value = describeError(error)
  }
}

async function setAutoApprove(value: boolean) {
  saving.value = true
  saved.value = false
  problem.value = null
  try {
    policy.value = await api.put<ReviewPolicy>('/api/v1/settings/review', { autoApproveGreen: value })
    saved.value = true
  } catch (error) {
    problem.value = describeError(error)
  } finally {
    saving.value = false
  }
}

async function toggleTeam(team: TeamSummary) {
  if (open.value?.id === team.id) {
    open.value = null
    return
  }
  try {
    open.value = await api.get<TeamDetail>(`/api/v1/teams/${team.id}`)
  } catch (error) {
    problem.value = describeError(error)
  }
}

onMounted(load)
</script>

<template>
  <div class="space-y-8">
    <header class="space-y-1">
      <p class="text-sm font-medium text-primary-700 dark:text-primary-100">Tending the gate</p>
      <h1 class="text-2xl font-semibold">Settings</h1>
      <p class="text-surface-600 dark:text-surface-300">How flock reviews what comes in, and the teams your identity provider sends it.</p>
    </header>

    <Message v-if="problem" severity="error" :closable="false" data-test="problem">{{ problem }}</Message>

    <section class="space-y-3 rounded-xl border border-surface-200 p-5 dark:border-surface-800" aria-labelledby="review-heading">
      <h2 id="review-heading" class="font-semibold">Review</h2>
      <div v-if="policy" class="flex items-start gap-3">
        <ToggleSwitch
          input-id="auto-approve-green"
          :model-value="policy.autoApproveGreen"
          :disabled="saving"
          data-test="auto-approve-green"
          @update:model-value="setAutoApprove"
        />
        <div class="space-y-1">
          <label for="auto-approve-green" class="font-medium">Green versions join on their own</label>
          <p class="text-sm text-surface-500">
            A new version in a line already in the flock, with no advisory, no new install hooks and the same publisher, is approved
            without a reviewer. Turn this off and a team lead decides every version.
          </p>
          <p class="text-xs text-surface-500" data-test="policy-changed">
            <template v-if="policy.updatedBy">Last changed by {{ policy.updatedBy }} {{ ago(policy.updatedAt!) }}.</template>
            <template v-else>Set by flock's configuration.</template>
            <span v-if="saved" class="ml-1 text-primary-700 dark:text-primary-200">Saved.</span>
          </p>
        </div>
      </div>
    </section>

    <section class="space-y-3 rounded-xl border border-surface-200 p-5 dark:border-surface-800" aria-labelledby="provisioning-heading">
      <h2 id="provisioning-heading" class="font-semibold">Provisioning</h2>
      <template v-if="provisioning">
        <p class="text-sm" data-test="provisioning">
          <Tag
            :severity="provisioning.configured ? 'success' : 'secondary'"
            :value="provisioning.configured ? `Provisioning from ${provisioning.provider}` : 'Not set up'"
          />
          <span class="ml-2 text-surface-600 dark:text-surface-300">
            {{ provisioning.people }} people and {{ provisioning.teams }} teams provisioned<template v-if="provisioning.lastProvisionedAt">,
              last {{ ago(provisioning.lastProvisionedAt) }}</template>.
            {{ provisioning.liveTokens }} live provisioning token{{ provisioning.liveTokens === 1 ? '' : 's' }}.
          </span>
        </p>
        <p class="text-sm text-surface-500">
          Point your identity provider's SCIM client at <code class="text-xs">{{ provisioning.scimPath }}</code> with a provisioning token from
          Keys and vaults. Groups become teams, and people removed there lose their flock roles and tokens here.
        </p>
      </template>
    </section>

    <section class="space-y-3" aria-labelledby="teams-heading">
      <h2 id="teams-heading" class="font-semibold">Teams</h2>
      <p v-if="!teams.length" class="text-sm text-surface-500" data-test="no-teams">No teams yet. They arrive when your identity provider provisions groups.</p>
      <ul class="divide-y divide-surface-100 rounded-xl border border-surface-200 dark:divide-surface-800 dark:border-surface-800" data-test="teams">
        <li v-for="team in teams" :key="team.id" data-test="team-row" :data-name="team.name">
          <button
            type="button"
            class="flex w-full items-center gap-3 px-4 py-3 text-left hover:bg-surface-50 dark:hover:bg-surface-800"
            :aria-expanded="open?.id === team.id"
            @click="toggleTeam(team)"
          >
            <i :class="open?.id === team.id ? 'pi pi-chevron-down' : 'pi pi-chevron-right'" aria-hidden="true" />
            <span class="flex-1 font-medium">{{ team.name }}</span>
            <span class="text-sm text-surface-500">{{ team.members }} {{ team.members === 1 ? 'person' : 'people' }}</span>
          </button>
          <ul v-if="open?.id === team.id" class="space-y-1 px-11 pb-3 text-sm" data-test="members">
            <li v-for="member in open.members" :key="member.id">
              {{ member.name }} <span class="text-surface-500">{{ member.email ?? member.userName }}</span>
            </li>
          </ul>
        </li>
      </ul>
    </section>
  </div>
</template>
