<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import Button from 'primevue/button'
import Message from 'primevue/message'
import Select from 'primevue/select'
import Tag from 'primevue/tag'
import { describeError } from '../api/client'
import type { CheckOutcome, EvidenceDay, EvidenceStatus, Group, RiskProfile, SealedDay } from '../api/types'
import { api, useAuth } from '../auth/useAuth'
import { loadGroups } from '../groups'
import { ago } from '../requests'

const auth = useAuth()
const route = useRoute()
const canApprove = computed(() => auth.permissions.value.includes('flock.assess'))

const today = new Date().toISOString().slice(0, 10)
const status = ref<EvidenceStatus | null>(null)
const profile = ref<RiskProfile | null>(null)
const days = ref<SealedDay[]>([])
const groups = ref<Group[]>([])
const date = ref(typeof route.query.date === 'string' ? route.query.date : today)
const scope = ref<string | null>(null)
const day = ref<EvidenceDay | null>(null)
const problem = ref<string | null>(null)
const approving = ref(false)

const outcomes: Record<CheckOutcome, { label: string; severity: 'success' | 'danger' | 'secondary'; icon: string }> = {
  pass: { label: 'Passed', severity: 'success', icon: 'pi pi-check' },
  fail: { label: 'Failed', severity: 'danger', icon: 'pi pi-times' },
  manual: { label: 'Attested outside flock', severity: 'secondary', icon: 'pi pi-user' },
}

const dayOptions = computed(() => [
  { label: `Today so far (${today})`, value: today },
  ...days.value.map((d) => ({ label: `${d.date} · ${d.failed ? `${d.failed} failed` : 'all passed'}${d.changed ? ' · changed' : ''}`, value: d.date })),
])
const scopeOptions = computed(() => [
  { label: 'All of flock', value: null },
  ...groups.value.map((g) => ({ label: `${g.name} (${g.kind})`, value: g.key })),
])
const short = (sha: string | null | undefined) => (sha ? sha.slice(0, 12) : '–')
const label = (id: string) => id.replace(/^supplychain\./, '').replace(/[._]/g, ' ')

async function loadDay() {
  problem.value = null
  try {
    const query = scope.value ? `?group=${encodeURIComponent(scope.value)}` : ''
    day.value = await api.get<EvidenceDay>(`/api/v1/evidence/days/${date.value}/checks${query}`)
  } catch (error) {
    day.value = null
    problem.value = describeError(error)
  }
}

async function load() {
  problem.value = null
  try {
    ;[status.value, profile.value, days.value, groups.value] = await Promise.all([
      api.get<EvidenceStatus>('/api/v1/evidence'),
      api.get<RiskProfile>('/api/v1/evidence/risk-profile'),
      api.get<SealedDay[]>('/api/v1/evidence/days'),
      loadGroups(),
    ])
  } catch (error) {
    problem.value = describeError(error)
  }
  await loadDay()
}

async function approve() {
  approving.value = true
  problem.value = null
  try {
    profile.value = await api.post<RiskProfile>('/api/v1/evidence/risk-profile')
    await loadDay()
  } catch (error) {
    problem.value = describeError(error)
  } finally {
    approving.value = false
  }
}

/** Saves the signed day, exactly as flock serves it, for checking offline. */
async function download() {
  try {
    const envelope = await api.text(`/api/v1/evidence/days/${date.value}`)
    const link = document.createElement('a')
    link.href = URL.createObjectURL(new Blob([envelope], { type: 'application/json' }))
    link.download = `flock-evidence-${date.value}.dsse.json`
    link.click()
    URL.revokeObjectURL(link.href)
  } catch (error) {
    problem.value = describeError(error)
  }
}

onMounted(load)
</script>

<template>
  <div class="space-y-8">
    <header class="space-y-1">
      <p class="text-sm font-medium text-primary-700 dark:text-primary-100">Proof of care</p>
      <h1 class="text-2xl font-semibold">Evidence</h1>
      <p class="text-surface-600 dark:text-surface-300">
        Each UTC day flock checks how the supply chain was governed, seals the result, signs it and links it to the day before. Your GRC platform
        collects it; the decisions behind it stay here.
      </p>
      <RouterLink to="/evidence/report" class="inline-flex items-center gap-1 text-sm font-medium text-primary-700 underline dark:text-primary-100" data-test="report-link">
        <i class="pi pi-chart-bar" aria-hidden="true" /> Report for the committee or board
      </RouterLink>
    </header>

    <Message v-if="problem" severity="error" :closable="false" data-test="problem">{{ problem }}</Message>
    <Message v-if="status && !status.signingConfigured" severity="warn" :closable="false" data-test="no-key">
      No signing key is configured, so no day is sealed yet. A super admin sets <code>Assurance:Signing:KeyFile</code>; the facts are kept meanwhile.
    </Message>
    <Message v-else-if="status?.signingEphemeral" severity="warn" :closable="false" data-test="ephemeral-key">
      Days are signed with a throwaway key (development only): they can't be verified after a restart.
    </Message>

    <section class="space-y-3 rounded-xl border border-surface-200 p-5 dark:border-surface-800" aria-labelledby="profile-heading" data-test="risk-profile">
      <h2 id="profile-heading" class="font-semibold">Risk profile</h2>
      <template v-if="profile">
        <p class="text-sm">
          <Tag
            :severity="profile.matches ? 'success' : 'warn'"
            :value="profile.matches ? 'The review policy matches the approved risk profile' : profile.approved ? 'The review policy has changed since it was approved' : 'No risk profile approved yet'"
            data-test="profile-state"
          />
        </p>
        <p class="text-sm text-surface-600 dark:text-surface-300">
          In force: <code class="text-xs">{{ short(profile.live.sha256) }}</code>
          <template v-if="profile.approved">
            · approved <code class="text-xs">{{ short(profile.approved.sha256) }}</code> by {{ profile.approved.approvedBy }} {{ ago(profile.approved.approvedAt) }}
          </template>
        </p>
        <details class="text-sm">
          <summary class="cursor-pointer text-surface-500">The policy in force</summary>
          <pre class="mt-2 overflow-x-auto rounded bg-surface-50 p-3 text-xs dark:bg-surface-800">{{ JSON.stringify(profile.live.document, null, 2) }}</pre>
        </details>
        <Button
          v-if="canApprove && !profile.matches"
          label="Approve the policy in force as the risk profile"
          icon="pi pi-verified"
          :loading="approving"
          data-test="approve-profile"
          @click="approve"
        />
        <p v-else-if="!profile.matches" class="text-xs text-surface-500">A cyber lead approves the risk profile.</p>
      </template>
    </section>

    <section class="space-y-4" aria-labelledby="checks-heading">
      <div class="flex flex-wrap items-end gap-3">
        <h2 id="checks-heading" class="flex-1 font-semibold">Checks</h2>
        <div class="space-y-1">
          <label for="evidence-day" class="text-xs text-surface-500">Day</label>
          <Select v-model="date" input-id="evidence-day" aria-label="Day" :options="dayOptions" option-label="label" option-value="value" class="w-72" @change="loadDay" />
        </div>
        <div class="space-y-1">
          <label for="evidence-scope" class="text-xs text-surface-500">For</label>
          <Select v-model="scope" input-id="evidence-scope" aria-label="For" :options="scopeOptions" option-label="label" option-value="value" class="w-56" @change="loadDay" />
        </div>
      </div>

      <template v-if="day">
        <p class="text-sm text-surface-600 dark:text-surface-300" data-test="day-summary">
          <Tag v-if="day.sealed" severity="success" icon="pi pi-lock" value="Sealed and signed" />
          <Tag v-else :value="day.final ? 'Not sealed' : 'Still going'" severity="secondary" />
          <span class="ml-2">{{ day.summary.passed }} passed, {{ day.summary.failed }} failed, {{ day.summary.manual }} attested outside flock.</span>
          <template v-if="day.sealed">
            <span class="ml-1">Statement <code class="text-xs">{{ short(day.sha256) }}</code><template v-if="day.previous">, after {{ day.previous.date }}</template>.</span>
            <Button label="Download signed day" icon="pi pi-download" size="small" text data-test="download" @click="download" />
          </template>
        </p>
        <ul class="divide-y divide-surface-100 rounded-xl border border-surface-200 dark:divide-surface-800 dark:border-surface-800" data-test="checks">
          <li v-for="check in day.checks" :key="check.id" class="flex flex-wrap items-start gap-3 px-4 py-3" data-test="check" :data-id="check.id" :data-outcome="check.outcome">
            <span class="flex-1">
              <span class="block font-medium capitalize">{{ label(check.id) }}</span>
              <span class="block text-sm text-surface-600 dark:text-surface-300">{{ check.observation }}</span>
              <code class="text-xs text-surface-500">{{ check.id }}</code>
            </span>
            <Tag :severity="outcomes[check.outcome].severity" :icon="outcomes[check.outcome].icon" :value="outcomes[check.outcome].label" />
          </li>
        </ul>
      </template>
    </section>
  </div>
</template>
