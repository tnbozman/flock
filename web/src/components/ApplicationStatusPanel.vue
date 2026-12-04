<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import Button from 'primevue/button'
import Message from 'primevue/message'
import Tag from 'primevue/tag'
import { describeError } from '../api/client'
import type { ApplicationStatus, Finding, Group } from '../api/types'
import { api } from '../auth/useAuth'

const props = defineProps<{ group: Group; canRecord: boolean }>()

const status = ref<ApplicationStatus | null>(null)
const problem = ref<string | null>(null)
const recording = ref(false)
const recordProblem = ref<string | null>(null)
const version = ref('')
const environment = ref(props.group.environments[0] ?? '')
const sbom = ref<File | null>(null)

const path = computed(() => `/api/v1/applications/${encodeURIComponent(props.group.key)}`)

const checkLabels: Record<string, string> = {
  'supplychain.app.sbom_current': 'SBOM for every environment',
  'supplychain.app.components_approved': 'Every component came through flock',
  'supplychain.app.fixes_in_window': 'Fixes taken within the patch window',
  'supplychain.app.no_unsupported_components': 'Nothing shipped is gone upstream or deprecated',
  'supplychain.app.exceptions_current': 'Unfixed risks accepted',
}
const label = (id: string) => checkLabels[id] ?? id.replace(/^supplychain\./, '').replace(/[._]/g, ' ')
const outcomeSeverity = { pass: 'success', fail: 'danger', manual: 'secondary' } as const
const stateLabel: Record<Finding['state'], { label: string; severity: 'danger' | 'warn' | 'info' | 'secondary' }> = {
  overdue: { label: 'Overdue', severity: 'danger' },
  'no-fix': { label: 'No fix, not accepted', severity: 'warn' },
  'in-window': { label: 'In window', severity: 'info' },
  accepted: { label: 'Accepted', severity: 'secondary' },
}
const day = (iso: string | null) => (iso ? iso.slice(0, 10) : '')
const component = (purl: string) => decodeURIComponent(purl.replace(/^pkg:/, ''))

async function load() {
  problem.value = null
  try {
    status.value = await api.get<ApplicationStatus>(`${path.value}/status`)
  } catch (error) {
    problem.value = describeError(error)
  }
}

function pick(event: Event) {
  sbom.value = (event.target as HTMLInputElement).files?.[0] ?? null
}

/** Records a release by hand, as CI would: the SBOM is sent as it parses, and flock keeps only its package URLs. */
async function record() {
  if (!sbom.value) return
  recording.value = true
  recordProblem.value = null
  try {
    let parsed: unknown
    try {
      parsed = JSON.parse(await sbom.value.text())
    } catch {
      recordProblem.value = 'That file isn’t JSON. Choose a CycloneDX JSON SBOM.'
      return
    }
    const query = new URLSearchParams()
    if (version.value.trim()) query.set('version', version.value.trim())
    if (environment.value) query.set('environment', environment.value)
    await api.post(`${path.value}/sboms${query.size ? `?${query}` : ''}`, parsed)
    sbom.value = null
    version.value = ''
    await load()
  } catch (error) {
    recordProblem.value = describeError(error)
  } finally {
    recording.value = false
  }
}

/** Saves a release's CycloneDX VEX, exactly as flock serves it. */
async function downloadVex(release: { version: string; environment: string }) {
  try {
    const vex = await api.text(`${path.value}/releases/${encodeURIComponent(release.version)}/vex?environment=${encodeURIComponent(release.environment)}`)
    const link = document.createElement('a')
    link.href = URL.createObjectURL(new Blob([vex], { type: 'application/vnd.cyclonedx+json' }))
    link.download = `${props.group.key}-${release.version}-${release.environment}.vex.json`
    link.click()
    URL.revokeObjectURL(link.href)
  } catch (error) {
    problem.value = describeError(error)
  }
}

onMounted(load)
</script>

<template>
  <section class="space-y-4 rounded-lg border border-surface-200 p-4 dark:border-surface-800" aria-label="Patching status" data-test="app-status">
    <Message v-if="problem" severity="error" :closable="false" data-test="status-problem">{{ problem }}</Message>
    <p v-if="!status && !problem" class="text-surface-500">Working out what {{ group.name }} ships…</p>
    <template v-if="status">
      <div class="flex flex-wrap items-baseline justify-between gap-2">
        <h3 class="font-medium">Patching status</h3>
        <p class="text-xs text-surface-500" data-test="status-source">
          <template v-if="status.source === 'sbom'">From the release SBOMs CI recorded.</template>
          <template v-else>No release SBOM yet: judged from the lockfiles flock has seen.</template>
        </p>
      </div>
      <p class="text-sm" data-test="status-summary">
        <strong :class="status.summary.overdue ? 'text-red-700 dark:text-red-300' : ''">{{ status.summary.overdue }} overdue</strong>
        · {{ status.summary.inWindow }} in window · {{ status.summary.noFix }} with no fix · {{ status.summary.accepted }} accepted
      </p>
      <ul class="space-y-1" data-test="app-checks">
        <li v-for="check in status.checks" :key="check.id" class="flex items-start gap-2" data-test="app-check" :data-id="check.id">
          <Tag :severity="outcomeSeverity[check.outcome]" :value="check.outcome" class="shrink-0" />
          <span><span class="font-medium">{{ label(check.id) }}</span> <span class="text-surface-600 dark:text-surface-300">{{ check.observation }}</span></span>
        </li>
      </ul>

      <div v-if="status.findings.length" class="overflow-x-auto">
        <table class="w-full text-left text-xs" data-test="findings">
          <thead class="text-surface-500">
            <tr><th class="py-1 pr-3">Component</th><th class="pr-3">Advisory</th><th class="pr-3">State</th><th class="pr-3">Fix</th><th class="pr-3">Due</th><th>Where</th></tr>
          </thead>
          <tbody>
            <tr v-for="finding in status.findings" :key="finding.purl + finding.advisory" data-test="finding" :data-state="finding.state">
              <td class="py-1 pr-3 font-mono">{{ component(finding.purl) }}</td>
              <td class="pr-3"><a :href="finding.url" target="_blank" rel="noopener" class="underline">{{ finding.advisory }}</a></td>
              <td class="pr-3"><Tag :severity="stateLabel[finding.state].severity" :value="stateLabel[finding.state].label" /></td>
              <td class="pr-3 font-mono">{{ finding.malicious ? 'remove it' : finding.fixedIn ?? '—' }}</td>
              <td class="pr-3">{{ finding.state === 'accepted' ? `until ${day(finding.acceptedUntil)}` : day(finding.due) }}</td>
              <td>{{ finding.environments.join(', ') }}</td>
            </tr>
          </tbody>
        </table>
      </div>
      <p v-else class="text-sm text-surface-500" data-test="no-findings">No known vulnerability in what it ships.</p>

      <div v-if="status.unsupported?.length" data-test="unsupported">
        <h4 class="text-xs font-medium text-surface-500">Unsupported components</h4>
        <ul class="space-y-1 text-xs">
          <li v-for="item in status.unsupported" :key="item.purl" class="flex flex-wrap items-center gap-2" data-test="unsupported-component" :data-why="item.why">
            <span class="font-mono">{{ component(item.purl) }}</span>
            <Tag :severity="item.why === 'lost' ? 'danger' : 'warn'" :value="item.why === 'lost' ? 'Gone upstream' : 'Deprecated'" />
            <span v-if="item.detail" class="text-surface-600 dark:text-surface-300">“{{ item.detail }}”</span>
            <span class="text-surface-500">{{ item.environments.join(', ') }}</span>
          </li>
        </ul>
      </div>

      <div v-if="status.releases.length">
        <h4 class="text-xs font-medium text-surface-500">Releases</h4>
        <ul class="text-xs" data-test="releases">
          <li v-for="release in status.releases" :key="release.environment + release.version" class="flex flex-wrap items-center gap-2" data-test="release">
            <span class="font-mono">{{ release.version }}</span>
            <span>in {{ release.environment }}{{ release.current ? '' : ' (previous)' }},</span>
            <span class="text-surface-500">{{ release.components }} components, from {{ release.recordedBy }} on {{ day(release.recordedAt) }}</span>
            <Button label="VEX" icon="pi pi-download" size="small" text data-test="download-vex" @click="downloadVex(release)" />
          </li>
        </ul>
      </div>
    </template>

    <form v-if="canRecord" class="flex flex-wrap items-end gap-3 border-t border-surface-100 pt-3 text-sm dark:border-surface-800" data-test="record-release" @submit.prevent="record">
      <label class="flex flex-col gap-1">
        <span class="text-xs text-surface-500">CycloneDX SBOM (JSON)</span>
        <input type="file" accept=".json,application/json" data-test="sbom-file" @change="pick" />
      </label>
      <label class="flex flex-col gap-1">
        <span class="text-xs text-surface-500">Version</span>
        <input v-model="version" class="rounded border border-surface-300 px-2 py-1 dark:border-surface-700 dark:bg-surface-900" placeholder="from the SBOM" data-test="release-version" />
      </label>
      <label v-if="group.environments.length > 1" class="flex flex-col gap-1">
        <span class="text-xs text-surface-500">Environment</span>
        <select v-model="environment" class="rounded border border-surface-300 px-2 py-1 dark:border-surface-700 dark:bg-surface-900" data-test="release-environment">
          <option v-for="env in group.environments" :key="env" :value="env">{{ env }}</option>
        </select>
      </label>
      <Button type="submit" label="Record a release" icon="pi pi-upload" size="small" severity="secondary" :loading="recording" :disabled="!sbom" data-test="record" />
      <p class="basis-full text-xs text-surface-500">CI records releases itself with <code>flock sbom push</code>; this is for the odd one by hand. flock keeps package URLs, not the SBOM.</p>
      <Message v-if="recordProblem" severity="error" :closable="false" class="basis-full" data-test="record-problem">{{ recordProblem }}</Message>
    </form>
  </section>
</template>
