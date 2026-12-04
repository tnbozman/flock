<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import Button from 'primevue/button'
import Checkbox from 'primevue/checkbox'
import Message from 'primevue/message'
import Select from 'primevue/select'
import SelectButton from 'primevue/selectbutton'
import Tag from 'primevue/tag'
import { describeError } from '../api/client'
import type { Dashboard, Group, ReplayCase, ReplayResult } from '../api/types'
import { api, useAuth } from '../auth/useAuth'
import { loadGroups } from '../groups'

const auth = useAuth()
const canReplay = computed(() => auth.permissions.value.includes('flock.administer'))

const windows = [
  { label: '7 days', value: 7 },
  { label: '30 days', value: 30 },
  { label: '90 days', value: 90 },
]
const days = ref(30)
const dashboard = ref<Dashboard | null>(null)
const problem = ref<string | null>(null)
/** An application or portfolio to narrow the dashboard to; none for all of flock. */
const group = ref<string | null>(null)
const groups = ref<Group[]>([])
const groupOptions = computed(() => [{ label: 'All of flock', value: null }, ...groups.value.map((g) => ({ label: `${g.name} (${g.kind})`, value: g.key }))])

async function load() {
  problem.value = null
  try {
    const scope = group.value ? `&group=${encodeURIComponent(group.value)}` : ''
    dashboard.value = await api.get<Dashboard>(`/api/v1/insights/dashboard?days=${days.value}${scope}`)
  } catch (error) {
    problem.value = describeError(error)
  }
}

function changeWindow(value: number | null) {
  if (value === null) return
  days.value = value
  void load()
}

const hours = (value: number | null) =>
  value === null ? '–' : value < 1 ? `${Math.round(value * 60)} min` : value < 48 ? `${Math.round(value * 10) / 10} h` : `${Math.round(value / 2.4) / 10} days`
const percent = (value: number | null) => (value === null ? '–' : `${Math.round(value * 100)}%`)

const tiles = computed(() => {
  const r = dashboard.value?.requests
  if (!r) return []
  return [
    { key: 'submitted', label: 'Needed a decision', value: String(r.submitted) },
    { key: 'approved', label: 'Approved', value: String(r.approved), hint: `${percent(r.autoApprovalRate)} by policy` },
    { key: 'rejected', label: 'Turned away', value: String(r.rejected) },
    { key: 'pending', label: 'Waiting', value: String(r.pending) },
    { key: 'wait', label: 'Median wait for a person', value: hours(r.medianHoursToDecision) },
  ]
})

const safetyTiles = computed(() => {
  const s = dashboard.value?.safety
  if (!s) return []
  return [
    { key: 'quarantined', label: 'Versions quarantined', value: s.quarantined },
    { key: 'risk', label: 'Risks accepted', value: s.riskAccepted },
    { key: 'lost', label: 'Lost sheep gone', value: s.lostSheep },
    { key: 'mismatch', label: 'Changed hashes refused', value: s.integrityMismatches },
    { key: 'scans', label: 'Scans and head counts', value: s.scans + s.headCounts },
  ]
})

const busiestDay = computed(() => Math.max(1, ...(dashboard.value?.daily.map((d) => d.submitted) ?? [1])))
const tierTotal = computed(() => {
  const t = dashboard.value?.tiers
  return t ? t.green + t.amber + t.red : 0
})

// The rule replay: what auto-approving more (or less) would have done over the window.
const tierChoices = ['green', 'amber', 'red'] as const
const ruleTiers = ref<string[]>(['green'])
const ruleEcosystems = ref<string[]>([])
const holdSignals = ref<string[]>([])
const replayDays = ref(90)
const replaying = ref(false)
const replay = ref<ReplayResult | null>(null)
const replayProblem = ref<string | null>(null)
const knownSignals = computed(() => {
  const seen = new Set(['install-scripts', 'typosquat', 'publisher-changed', 'major-version', 'new-package'])
  dashboard.value?.topSignals.forEach((s) => seen.add(s.code))
  return [...seen].sort()
})
const ecosystems = computed(() => dashboard.value?.byEcosystem.map((e) => e.ecosystem) ?? [])

async function runReplay() {
  replaying.value = true
  replayProblem.value = null
  try {
    replay.value = await api.post<ReplayResult>('/api/v1/insights/replay', {
      tiers: ruleTiers.value,
      ecosystems: ruleEcosystems.value,
      holdSignals: holdSignals.value,
      days: replayDays.value,
    })
  } catch (error) {
    replay.value = null
    replayProblem.value = describeError(error)
  } finally {
    replaying.value = false
  }
}

const describeCase = (c: ReplayCase) =>
  `${c.project} (${c.ecosystem}${c.tier ? `, ${c.tier}` : ''}): ${c.versions.slice(0, 3).join(', ')}${c.versions.length > 3 ? ` and ${c.versions.length - 3} more` : ''}`

onMounted(async () => {
  await load()
  groups.value = await loadGroups()
})
</script>

<template>
  <div class="space-y-8">
    <header class="flex flex-wrap items-end justify-between gap-4">
      <div class="space-y-1">
        <p class="text-sm font-medium text-primary-700 dark:text-primary-100">The health of the herd</p>
        <h1 class="text-2xl font-semibold">Insights</h1>
        <p class="text-surface-600 dark:text-surface-300">What came to the gate, how it was decided, and what kept the flock safe.</p>
      </div>
      <div class="flex flex-wrap items-center gap-3">
        <Select
          v-if="groups.length"
          v-model="group"
          :options="groupOptions"
          option-label="label"
          option-value="value"
          aria-label="For"
          class="w-56"
          data-test="group"
          @change="load"
        />
        <SelectButton
          :model-value="days"
          :options="windows"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          aria-label="Window"
          data-test="window"
          @update:model-value="changeWindow"
        />
      </div>
    </header>

    <Message v-if="problem" severity="error" :closable="false" data-test="problem">{{ problem }}</Message>

    <template v-if="dashboard">
      <section aria-labelledby="highlights-heading" class="space-y-2 rounded-xl border border-primary-200 bg-primary-50 p-5 dark:border-primary-800 dark:bg-primary-950">
        <h2 id="highlights-heading" class="font-semibold">Worth knowing</h2>
        <ul class="list-disc space-y-1 pl-5 text-sm" data-test="highlights">
          <li v-for="highlight in dashboard.highlights" :key="highlight">{{ highlight }}</li>
        </ul>
      </section>

      <section aria-labelledby="requests-heading" class="space-y-3">
        <h2 id="requests-heading" class="font-semibold">Requests in the last {{ dashboard.days }} days</h2>
        <dl class="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-5" data-test="request-tiles">
          <div v-for="tile in tiles" :key="tile.key" class="rounded-xl border border-surface-200 p-4 dark:border-surface-800" :data-test="`tile-${tile.key}`">
            <dt class="text-xs text-surface-500">{{ tile.label }}</dt>
            <dd class="text-2xl font-semibold">{{ tile.value }}</dd>
            <dd v-if="tile.hint" class="text-xs text-surface-500">{{ tile.hint }}</dd>
          </div>
        </dl>

        <figure class="rounded-xl border border-surface-200 p-4 dark:border-surface-800">
          <figcaption class="mb-2 text-xs text-surface-500">Requests arriving each day</figcaption>
          <div class="flex h-24 items-end gap-px" role="img" :aria-label="`Requests per day over ${dashboard.days} days`" data-test="daily">
            <div
              v-for="day in dashboard.daily"
              :key="day.day"
              class="flex-1 rounded-t bg-primary-400 dark:bg-primary-600"
              :style="{ height: `${(day.submitted / busiestDay) * 100}%`, minHeight: day.submitted ? '2px' : '0' }"
              :title="`${day.day}: ${day.submitted} asked, ${day.approved} approved, ${day.rejected} turned away`"
            />
          </div>
        </figure>
      </section>

      <div class="grid gap-6 lg:grid-cols-2">
        <section aria-labelledby="ecosystems-heading" class="space-y-2">
          <h2 id="ecosystems-heading" class="font-semibold">By ecosystem</h2>
          <p v-if="!dashboard.byEcosystem.length" class="text-sm text-surface-500">Nothing yet.</p>
          <table v-else class="w-full text-sm" data-test="ecosystems">
            <thead class="text-left text-xs text-surface-500">
              <tr>
                <th class="py-1 font-medium">Ecosystem</th>
                <th class="py-1 text-right font-medium">Asked</th>
                <th class="py-1 text-right font-medium">Approved</th>
                <th class="py-1 text-right font-medium">Turned away</th>
                <th class="py-1 text-right font-medium">Median wait</th>
              </tr>
            </thead>
            <tbody>
              <tr v-for="e in dashboard.byEcosystem" :key="e.ecosystem" class="border-t border-surface-100 dark:border-surface-800">
                <td class="py-1">{{ e.ecosystem }}</td>
                <td class="py-1 text-right">{{ e.submitted }}</td>
                <td class="py-1 text-right">{{ e.approved }}</td>
                <td class="py-1 text-right">{{ e.rejected }}</td>
                <td class="py-1 text-right">{{ hours(e.medianHoursToDecision) }}</td>
              </tr>
            </tbody>
          </table>
        </section>

        <section aria-labelledby="signals-heading" class="space-y-2">
          <h2 id="signals-heading" class="font-semibold">What sent versions to review</h2>
          <div v-if="tierTotal" class="flex h-3 overflow-hidden rounded-full" role="img" :aria-label="`${dashboard.tiers.green} green, ${dashboard.tiers.amber} amber, ${dashboard.tiers.red} red`" data-test="tiers">
            <div class="bg-green-500" :style="{ width: `${(dashboard.tiers.green / tierTotal) * 100}%` }" />
            <div class="bg-amber-400" :style="{ width: `${(dashboard.tiers.amber / tierTotal) * 100}%` }" />
            <div class="bg-red-500" :style="{ width: `${(dashboard.tiers.red / tierTotal) * 100}%` }" />
          </div>
          <p class="text-xs text-surface-500">{{ dashboard.tiers.green }} green, {{ dashboard.tiers.amber }} amber, {{ dashboard.tiers.red }} red versions</p>
          <ul class="space-y-1 text-sm" data-test="signals">
            <li v-for="signal in dashboard.topSignals" :key="signal.code" class="flex justify-between">
              <code class="text-xs">{{ signal.code }}</code><span>{{ signal.versions }}</span>
            </li>
          </ul>
        </section>
      </div>

      <section aria-labelledby="safety-heading" class="space-y-3">
        <h2 id="safety-heading" class="font-semibold">Keeping the flock safe</h2>
        <dl class="grid grid-cols-2 gap-3 sm:grid-cols-3 lg:grid-cols-5" data-test="safety">
          <div v-for="tile in safetyTiles" :key="tile.key" class="rounded-xl border border-surface-200 p-4 dark:border-surface-800">
            <dt class="text-xs text-surface-500">{{ tile.label }}</dt>
            <dd class="text-xl font-semibold">{{ tile.value }}</dd>
          </div>
        </dl>
      </section>
    </template>

    <section v-if="canReplay" aria-labelledby="replay-heading" class="space-y-4 rounded-xl border border-surface-200 p-5 dark:border-surface-800" data-test="replay">
      <div class="space-y-1">
        <h2 id="replay-heading" class="font-semibold">Try a rule before you turn it on</h2>
        <p class="text-sm text-surface-500">
          Replay an auto-approval rule against past requests. flock shows what it would have let in that a person turned away, and the
          waiting it would have saved. Nothing changes until you change the review policy in Settings.
        </p>
      </div>

      <fieldset class="space-y-2">
        <legend class="text-sm font-medium">Approve a tree on its own when every version is</legend>
        <div class="flex flex-wrap gap-4">
          <label v-for="tier in tierChoices" :key="tier" class="flex items-center gap-2 text-sm">
            <Checkbox v-model="ruleTiers" :value="tier" :input-id="`tier-${tier}`" :data-test="`tier-${tier}`" />
            {{ tier }}
          </label>
        </div>
      </fieldset>

      <fieldset v-if="ecosystems.length" class="space-y-2">
        <legend class="text-sm font-medium">Only for these ecosystems (none ticked: all)</legend>
        <div class="flex flex-wrap gap-4">
          <label v-for="ecosystem in ecosystems" :key="ecosystem" class="flex items-center gap-2 text-sm">
            <Checkbox v-model="ruleEcosystems" :value="ecosystem" :input-id="`ecosystem-${ecosystem}`" />
            {{ ecosystem }}
          </label>
        </div>
      </fieldset>

      <fieldset class="space-y-2">
        <legend class="text-sm font-medium">Always give a person trees with</legend>
        <div class="flex flex-wrap gap-4">
          <label v-for="signal in knownSignals" :key="signal" class="flex items-center gap-2 text-sm">
            <Checkbox v-model="holdSignals" :value="signal" :input-id="`hold-${signal}`" :data-test="`hold-${signal}`" />
            <code class="text-xs">{{ signal }}</code>
          </label>
        </div>
      </fieldset>

      <div class="flex flex-wrap items-center gap-3">
        <SelectButton v-model="replayDays" :options="[30, 60, 90]" :allow-empty="false" aria-label="Days of history" />
        <Button label="Replay against history" icon="pi pi-replay" :loading="replaying" :disabled="!ruleTiers.length" data-test="run-replay" @click="runReplay" />
      </div>

      <Message v-if="replayProblem" severity="error" :closable="false" data-test="replay-problem">{{ replayProblem }}</Message>

      <div v-if="replay" class="space-y-4" data-test="replay-result">
        <p class="font-medium" data-test="verdict">{{ replay.verdict }}</p>
        <dl class="grid grid-cols-2 gap-3 sm:grid-cols-4">
          <div class="rounded-lg bg-surface-50 p-3 dark:bg-surface-800">
            <dt class="text-xs text-surface-500">Auto-approved</dt>
            <dd class="text-lg font-semibold" data-test="would-auto">{{ replay.wouldAutoApprove }} of {{ replay.considered }}</dd>
          </div>
          <div class="rounded-lg bg-surface-50 p-3 dark:bg-surface-800">
            <dt class="text-xs text-surface-500">Agreed with a person</dt>
            <dd class="text-lg font-semibold">{{ replay.agreedWithPeople }}</dd>
          </div>
          <div class="rounded-lg bg-surface-50 p-3 dark:bg-surface-800">
            <dt class="text-xs text-surface-500">Waiting saved</dt>
            <dd class="text-lg font-semibold">{{ hours(replay.reviewHoursSaved) }}</dd>
          </div>
          <div class="rounded-lg bg-surface-50 p-3 dark:bg-surface-800">
            <dt class="text-xs text-surface-500">Approved by policy today</dt>
            <dd class="text-lg font-semibold">{{ replay.autoApprovedToday }}</dd>
          </div>
        </dl>

        <div v-if="replay.wouldHaveLetIn.length" class="space-y-2">
          <h3 class="flex items-center gap-2 text-sm font-semibold">
            <Tag severity="danger" value="Look at these first" />Would have let in what a person turned away
          </h3>
          <ul class="space-y-2 text-sm" data-test="let-in">
            <li v-for="c in replay.wouldHaveLetIn" :key="c.requestId">
              <RouterLink :to="`/requests/${c.requestId}`" class="font-medium underline">{{ describeCase(c) }}</RouterLink>
              <span class="block text-surface-500">{{ c.decidedBy }}: {{ c.reason }}</span>
            </li>
          </ul>
        </div>

        <div v-if="replay.wouldSendToReview.length" class="space-y-2">
          <h3 class="text-sm font-semibold">Would give a person what flock approved by policy</h3>
          <ul class="space-y-1 text-sm" data-test="to-review">
            <li v-for="c in replay.wouldSendToReview" :key="c.requestId">
              <RouterLink :to="`/requests/${c.requestId}`" class="underline">{{ describeCase(c) }}</RouterLink>
            </li>
          </ul>
        </div>
      </div>
    </section>
  </div>
</template>
