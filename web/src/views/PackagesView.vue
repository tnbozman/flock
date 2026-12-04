<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import Button from 'primevue/button'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Select from 'primevue/select'
import Tag from 'primevue/tag'
import { describeError } from '../api/client'
import FixPathPanel from '../components/FixPathPanel.vue'
import NotesPanel from '../components/NotesPanel.vue'
import type { HistoryEntry, PackageState, PackageVersionView } from '../api/types'
import { api } from '../auth/useAuth'
import { packageStates } from '../packageStates'
import { ago } from '../requests'

const route = useRoute()
const states: PackageState[] = ['Approved', 'Rejected', 'Quarantined', 'MissingUpstream']
const text = ref(typeof route.query.q === 'string' ? route.query.q : '')
const state = ref<PackageState | null>(states.find((s) => s === route.query.state) ?? null)
const versions = ref<PackageVersionView[]>([])
const problem = ref<string | null>(null)
const loading = ref(false)

const opened = ref<{ ecosystem: string; name: string; version: string } | null>(null)
const fixing = ref<string | null>(null)

const purlOf = (v: PackageVersionView) => `pkg:${v.ecosystem}/${v.name}@${v.version}`
const history = ref<HistoryEntry[]>([])

const stateOptions = states.map((value) => ({
  value,
  label: packageStates[value].label,
}))

async function search() {
  loading.value = true
  problem.value = null
  const query = new URLSearchParams()
  if (text.value.trim()) query.set('q', text.value.trim())
  if (state.value) query.set('state', state.value)
  try {
    versions.value = await api.get<PackageVersionView[]>(`/api/v1/packages${query.size ? `?${query}` : ''}`)
  } catch (error) {
    problem.value = describeError(error)
  } finally {
    loading.value = false
  }
}

async function open(version: PackageVersionView) {
  opened.value = { ecosystem: version.ecosystem, name: version.name, version: version.version }
  history.value = []
  try {
    history.value = await api.get<HistoryEntry[]>(
      `/api/v1/packages/history?ecosystem=${encodeURIComponent(version.ecosystem)}&name=${encodeURIComponent(version.name)}`,
    )
  } catch (error) {
    problem.value = describeError(error)
  }
}

onMounted(search)
</script>

<template>
  <div class="space-y-6">
    <header class="space-y-1">
      <h1 class="text-2xl font-semibold">Packages</h1>
      <p class="text-surface-600 dark:text-surface-300">The fold: every version flock has decided on, who decided, and why.</p>
    </header>

    <form class="flex flex-col gap-2 sm:flex-row" role="search" @submit.prevent="search">
      <label for="package-search" class="sr-only">Package name</label>
      <InputText id="package-search" v-model="text" placeholder="Search by name" class="flex-1" autocomplete="off" />
      <Select v-model="state" :options="stateOptions" option-label="label" option-value="value" placeholder="Any state" show-clear aria-label="State" />
      <Button type="submit" label="Search" icon="pi pi-search" :loading="loading" />
    </form>

    <Message v-if="problem" severity="error" :closable="false">{{ problem }}</Message>
    <p v-else-if="!loading && !versions.length" class="text-sm text-surface-500" data-test="none">Nothing in the fold matches.</p>

    <div class="grid gap-6" :class="opened ? 'lg:grid-cols-[1fr_22rem]' : ''">
      <div v-if="versions.length" class="overflow-x-auto rounded-xl border border-surface-200 dark:border-surface-800">
        <table class="w-full text-left text-sm" data-test="versions">
          <thead class="bg-surface-50 text-xs uppercase text-surface-500 dark:bg-surface-900">
            <tr>
              <th scope="col" class="px-3 py-2">Package</th>
              <th scope="col" class="px-3 py-2">State</th>
              <th scope="col" class="px-3 py-2">Decided</th>
            </tr>
          </thead>
          <tbody class="divide-y divide-surface-100 dark:divide-surface-800">
            <tr v-for="v in versions" :key="`${v.ecosystem}/${v.name}@${v.version}`" data-test="version-row" :data-purl="`pkg:${v.ecosystem}/${v.name}@${v.version}`">
              <td class="px-3 py-2">
                <button type="button" class="font-mono hover:underline" @click="open(v)">{{ v.name }}@{{ v.version }}</button>
                <span class="ml-2 text-xs text-surface-500">{{ v.ecosystem }}</span>
                <p v-if="v.reason && v.state !== 'Approved'" class="text-xs text-surface-600 dark:text-surface-300">
                  {{ v.reason }}<span v-if="v.alternative"> Use <code>{{ v.alternative }}</code> instead.</span>
                </p>
                <button
                  v-if="v.state === 'Quarantined'"
                  type="button"
                  class="mt-1 text-xs text-primary-700 underline dark:text-primary-300"
                  :aria-expanded="fixing === purlOf(v)"
                  @click="fixing = fixing === purlOf(v) ? null : purlOf(v)"
                >
                  {{ fixing === purlOf(v) ? 'Hide the fix path' : 'How to get it out' }}
                </button>
                <FixPathPanel v-if="fixing === purlOf(v)" :purl="purlOf(v)" class="mt-2" />
              </td>
              <td class="px-3 py-2"><Tag :severity="packageStates[v.state].severity" :value="packageStates[v.state].label" /></td>
              <td class="px-3 py-2 text-xs text-surface-500">
                {{ v.decidedBy ?? 'flock' }} · {{ ago(v.updatedAt) }}
                <RouterLink v-if="v.requestId" :to="`/requests/${v.requestId}`" class="ml-1 underline">request</RouterLink>
              </td>
            </tr>
          </tbody>
        </table>
      </div>

      <aside v-if="opened" class="space-y-3" aria-labelledby="history-heading" data-test="history">
        <div class="flex items-center justify-between">
          <h2 id="history-heading" class="font-semibold"><span class="font-mono">{{ opened.name }}</span> history</h2>
          <Button icon="pi pi-times" text rounded aria-label="Close history" @click="opened = null" />
        </div>
        <ol class="space-y-3 border-l border-surface-200 pl-4 dark:border-surface-700">
          <li v-for="entry in history" :key="`${entry.version}-${entry.at}`" class="text-sm">
            <span class="font-mono">{{ entry.version }}</span>
            <span class="text-surface-500"> {{ packageStates[entry.from].label }} → </span>
            <span class="font-medium">{{ packageStates[entry.to].label }}</span>
            <p class="text-surface-600 dark:text-surface-300">{{ entry.reason }}</p>
            <p class="text-xs text-surface-500">{{ entry.by }} · {{ ago(entry.at) }}</p>
          </li>
        </ol>
        <NotesPanel :purl="`pkg:${opened.ecosystem}/${opened.name}@${opened.version}`" />
      </aside>
    </div>
  </div>
</template>
