<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute } from 'vue-router'
import Button from 'primevue/button'
import InputNumber from 'primevue/inputnumber'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Tag from 'primevue/tag'
import Textarea from 'primevue/textarea'
import { describeError } from '../api/client'
import FixPathPanel from '../components/FixPathPanel.vue'
import type { Assessment, HeadCountResult, Note, PackageVersionView, ScanResult, VersionAdvisories, WatchStatus } from '../api/types'
import { api, useAuth } from '../auth/useAuth'
import { looksLikePurl } from '../packageStates'
import { ago } from '../requests'

const { can } = useAuth()
const route = useRoute()
const canAssess = computed(() => can('flock.assess'))
const canCount = computed(() => can('flock.count'))

const quarantined = ref<PackageVersionView[]>([])
const fixing = ref<string | null>(null)
const toggleFix = (purl: string) => (fixing.value = fixing.value === purl ? null : purl)
const assessments = ref<Assessment[]>([])
const problem = ref<string | null>(null)

const purl = ref(typeof route.query.purl === 'string' ? route.query.purl : '')
const checked = ref<{ purl: string; result: VersionAdvisories } | null>(null)
const checking = ref(false)
const checkProblem = ref<string | null>(null)

const chosen = ref<string[]>([])
const rationale = ref('')
const days = ref(30)
const recording = ref(false)
const recordProblem = ref<string | null>(null)
const recorded = ref<Assessment | null>(null)

// Draft assessments on the version (from the flock agent or a person): a starting point, never a decision.
const drafts = ref<Note[]>([])
const startedFrom = ref<Note | null>(null)

const scanning = ref(false)
const scan = ref<ScanResult | null>(null)

const watch = ref<WatchStatus | null>(null)
const headCount = ref<HeadCountResult | null>(null)
const counting = ref(false)
const countProblem = ref<string | null>(null)

const acceptable = computed(() => checked.value?.result.advisories.filter((a) => !a.malicious) ?? [])
const malware = computed(() => checked.value?.result.advisories.some((a) => a.malicious) ?? false)

function percent(epss: number): string {
  return `${Math.round(epss * 100)}%`
}

/** "01:00:00" reads as "hour"; "00:15:00" as "15 minutes". */
function every(interval: string): string {
  const [h = '0', m = '0'] = interval.replace(/^\d+\./, '').split(':')
  const hours = Number(h)
  const minutes = Number(m)
  if (hours === 1 && minutes === 0) return 'hour'
  if (hours > 1 && minutes === 0) return `${hours} hours`
  return `${hours * 60 + minutes} minutes`
}

async function loadWatch() {
  // Both are background facts: if they can't be read, the rest of the page still works.
  const [status, count] = await Promise.allSettled([
    api.get<WatchStatus>('/api/v1/advisories/watch'),
    api.get<HeadCountResult | null>('/api/v1/head-count'),
  ])
  if (status.status === 'fulfilled') watch.value = status.value
  if (count.status === 'fulfilled') headCount.value = count.value
}

async function countFlock() {
  counting.value = true
  countProblem.value = null
  try {
    headCount.value = await api.post<HeadCountResult>('/api/v1/head-count')
  } catch (error) {
    countProblem.value = describeError(error)
  } finally {
    counting.value = false
  }
}

function day(iso: string): string {
  return iso.slice(0, 10)
}

async function loadPen() {
  problem.value = null
  try {
    const [pen, recent] = await Promise.all([
      api.get<PackageVersionView[]>('/api/v1/packages?state=Quarantined'),
      api.get<Assessment[]>('/api/v1/assessments'),
    ])
    quarantined.value = pen
    assessments.value = recent
  } catch (error) {
    problem.value = describeError(error)
  }
}

async function check(target = purl.value) {
  purl.value = target.trim()
  checkProblem.value = null
  recorded.value = null
  if (!looksLikePurl(purl.value)) {
    checkProblem.value = 'A version looks like pkg:npm/left-pad@1.3.0.'
    return
  }
  checking.value = true
  try {
    const result = await api.get<VersionAdvisories>(`/api/v1/advisories?purl=${encodeURIComponent(purl.value)}`)
    checked.value = { purl: purl.value, result }
    chosen.value = result.advisories.filter((a) => !a.malicious && a.severe && !a.accepted).map((a) => a.id)
    startedFrom.value = null
    await loadDrafts(purl.value)
  } catch (error) {
    checked.value = null
    checkProblem.value = describeError(error)
  } finally {
    checking.value = false
  }
}

async function loadDrafts(target: string) {
  // Drafts are a help, not a requirement: if they can't be read, the cyber lead assesses as usual.
  try {
    const notes = await api.get<Note[]>(`/api/v1/notes?purl=${encodeURIComponent(target)}`)
    drafts.value = notes.filter((n) => n.draft)
  } catch {
    drafts.value = []
  }
}

function drafter(note: Note): string {
  return note.agent ? `${note.agentName ?? 'an agent'}, for ${note.authorName}` : note.authorName
}

/** Fills the form from a draft. The cyber lead reads it, changes what they disagree with, and records it as theirs. */
function startFrom(note: Note) {
  if (!note.draft || !checked.value) return
  const offered = new Set(acceptable.value.map((a) => a.id))
  chosen.value = note.draft.advisoryIds.filter((id) => offered.has(id))
  rationale.value = note.draft.rationale
  days.value = note.draft.days
  startedFrom.value = note
}

async function assess() {
  if (!checked.value) return
  recordProblem.value = null
  if (!chosen.value.length) {
    recordProblem.value = 'Choose the advisories you accept.'
    return
  }
  if (rationale.value.trim().length < 20) {
    recordProblem.value = 'Say why the risk is acceptable: not reachable, mitigated, or needed with no fix yet.'
    return
  }
  recording.value = true
  try {
    const saved = await api.post<Assessment>('/api/v1/assessments', {
      purl: checked.value.purl,
      advisoryIds: chosen.value,
      rationale: rationale.value.trim(),
      days: days.value,
      draftNoteId: startedFrom.value?.id,
    })
    rationale.value = ''
    startedFrom.value = null
    const accepted = checked.value.purl
    await Promise.all([loadPen(), check(accepted)])
    recorded.value = saved
  } catch (error) {
    recordProblem.value = describeError(error)
  } finally {
    recording.value = false
  }
}

async function scanFlock() {
  scanning.value = true
  problem.value = null
  try {
    scan.value = await api.post<ScanResult>('/api/v1/advisories/scan')
    await loadPen()
  } catch (error) {
    problem.value = describeError(error)
  } finally {
    scanning.value = false
  }
}

onMounted(async () => {
  await Promise.all([loadPen(), loadWatch()])
  if (purl.value) await check()
})
</script>

<template>
  <div class="space-y-8">
    <header class="flex flex-wrap items-end justify-between gap-4">
      <div class="space-y-1">
        <h1 class="text-2xl font-semibold">Advisories</h1>
        <p class="text-surface-600 dark:text-surface-300">
          The sick pen. A severe advisory (malware, known exploited, high or critical, or likely to be exploited) quarantines a version at once.
          Only a cyber lead's risk assessment lets it back, and only until the assessment runs out.
        </p>
      </div>
      <Button v-if="canAssess" label="Scan the flock now" icon="pi pi-search" :loading="scanning" data-test="scan" @click="scanFlock" />
    </header>

    <Message v-if="problem" severity="error" :closable="false">{{ problem }}</Message>
    <Message v-if="scan" severity="info" :closable="true" data-test="scan-result" @close="scan = null">
      Checked {{ scan.checked }} {{ scan.checked === 1 ? 'version' : 'versions' }}: {{ scan.affected.length }} with advisories,
      {{ scan.quarantined }} quarantined just now.
    </Message>

    <section class="space-y-3 rounded-xl border border-surface-200 p-4 dark:border-surface-800" aria-labelledby="watch-heading" data-test="watch">
      <div class="flex flex-wrap items-start justify-between gap-3">
        <div class="space-y-1">
          <h2 id="watch-heading" class="text-lg font-semibold">Watching the flock</h2>
          <p class="text-sm text-surface-600 dark:text-surface-300">
            The watch checks every version against the malware, known-exploited and critical feeds on its own. Each night the head count looks for every
            approved version upstream; one that's gone is a lost sheep and leaves the flock.
          </p>
        </div>
        <Button
          v-if="canCount"
          label="Count the flock now"
          icon="pi pi-list-check"
          severity="secondary"
          :loading="counting"
          data-test="count"
          @click="countFlock"
        />
      </div>
      <div class="grid gap-3 text-sm sm:grid-cols-2">
        <div data-test="watch-status">
          <div class="font-medium">The watch</div>
          <template v-if="watch">
            <p v-if="!watch.enabled" class="text-surface-500">Off. Advisories are only checked when someone scans.</p>
            <template v-else>
              <p v-if="watch.failure" class="text-red-700 dark:text-red-300" data-test="watch-failing">
                Failing since {{ ago(watch.failingSince ?? '') }}: {{ watch.failure }}
              </p>
              <p v-else-if="watch.lastRunAt && watch.lastResult">
                Every {{ every(watch.interval) }}. Last looked {{ ago(watch.lastRunAt) }}: {{ watch.lastResult.checked }} checked,
                {{ watch.lastResult.quarantined }} quarantined.
              </p>
              <p v-else class="text-surface-500">Every {{ every(watch.interval) }}. Its first round hasn't run yet.</p>
            </template>
          </template>
          <p v-else class="text-surface-500">Not known.</p>
        </div>
        <div data-test="head-count">
          <div class="font-medium">The last head count</div>
          <template v-if="headCount">
            <p>
              {{ ago(headCount.finishedAt) }} by {{ headCount.by }}: {{ headCount.checked }} checked, {{ headCount.lost.length }} lost,
              {{ headCount.changed.length }} changed, {{ headCount.unreachable.length }} unreachable.
            </p>
            <p v-if="headCount.halted" class="text-amber-700 dark:text-amber-300" data-test="head-count-halted">{{ headCount.halted }}</p>
            <ul v-if="headCount.lost.length" class="mt-1 space-y-0.5" data-test="lost">
              <li v-for="lost in headCount.lost" :key="lost" class="font-mono text-xs">{{ lost }}</li>
            </ul>
          </template>
          <p v-else class="text-surface-500">None since flock started.</p>
        </div>
      </div>
      <Message v-if="countProblem" severity="error" :closable="false" data-test="count-problem">{{ countProblem }}</Message>
    </section>

    <section class="space-y-3" aria-labelledby="check-heading">
      <h2 id="check-heading" class="text-lg font-semibold">Check a version</h2>
      <form class="flex flex-wrap gap-2" @submit.prevent="check()">
        <InputText v-model="purl" placeholder="pkg:npm/left-pad@1.3.0" class="min-w-0 flex-1 font-mono" aria-label="Package URL" autocomplete="off" data-test="purl" />
        <Button type="submit" label="Check" icon="pi pi-shield" :loading="checking" data-test="check" />
      </form>
      <Message v-if="checkProblem" severity="error" :closable="false" data-test="check-problem">{{ checkProblem }}</Message>

      <div v-if="checked" class="space-y-4 rounded-xl border border-surface-200 p-4 dark:border-surface-800" data-test="checked">
        <p v-if="!checked.result.advisories.length" class="text-sm">No advisory affects <span class="font-mono">{{ checked.purl }}</span>.</p>
        <ul v-else class="space-y-3">
          <li v-for="advisory in checked.result.advisories" :key="advisory.id" class="space-y-1 text-sm" :data-test="`advisory-${advisory.id}`">
            <div class="flex flex-wrap items-center gap-2">
              <label v-if="canAssess && !advisory.malicious" class="flex items-center gap-1.5">
                <input v-model="chosen" type="checkbox" :value="advisory.id" />
                <span class="sr-only">Accept {{ advisory.id }}</span>
              </label>
              <a :href="advisory.url" target="_blank" rel="noopener noreferrer" class="font-mono font-medium underline">{{ advisory.id }}</a>
              <Tag v-if="advisory.malicious" severity="danger" value="Malware" />
              <Tag v-else-if="advisory.severe" severity="danger" :value="advisory.severity" />
              <Tag v-else severity="secondary" :value="advisory.severity" />
              <Tag v-if="advisory.knownExploited" severity="danger" value="Known exploited" />
              <span v-if="advisory.epss != null" class="text-xs text-surface-500">EPSS {{ percent(advisory.epss) }}</span>
              <Tag v-if="advisory.accepted" severity="success" :value="`Accepted until ${day(advisory.accepted.until)}`" />
            </div>
            <p class="text-surface-700 dark:text-surface-200">{{ advisory.summary }}</p>
            <p v-if="advisory.fixedIn.length" class="text-xs text-surface-500">Fixed in {{ advisory.fixedIn.join(', ') }}</p>
          </li>
        </ul>

        <Message v-if="malware" severity="error" :closable="false" data-test="malware">
          This version is reported as malware. Malware can't be risk-accepted; use another package.
        </Message>

        <div v-if="canAssess && acceptable.length && drafts.length" class="space-y-2 border-t border-surface-200 pt-4 dark:border-surface-800" data-test="drafts">
          <h3 class="font-semibold">Drafts to start from</h3>
          <p class="text-xs text-surface-500">A draft decides nothing. Read it, change what you disagree with, and record the assessment as yours.</p>
          <ul class="space-y-2">
            <li
              v-for="note in drafts"
              :key="note.id"
              class="rounded-lg border px-3 py-2 text-sm"
              :class="note.agent ? 'border-sky-200 bg-sky-50 dark:border-sky-900 dark:bg-sky-950' : 'border-surface-200 dark:border-surface-800'"
              data-test="draft"
            >
              <div class="flex flex-wrap items-center gap-2 text-xs text-surface-500">
                <Tag v-if="note.agent" severity="info" icon="pi pi-sparkles" value="Agent draft" />
                <Tag v-else severity="secondary" value="Draft" />
                <span data-test="draft-author">{{ drafter(note) }}</span>
                <span>· {{ ago(note.createdAt) }} · {{ note.draft?.advisoryIds.join(', ') }} · {{ note.draft?.days }} days</span>
              </div>
              <p class="mt-1 whitespace-pre-line break-words" data-test="draft-rationale">{{ note.draft?.rationale }}</p>
              <Button
                type="button"
                class="mt-2"
                size="small"
                outlined
                :label="startedFrom?.id === note.id ? 'Started from this draft' : 'Start from this draft'"
                icon="pi pi-pencil"
                :disabled="startedFrom?.id === note.id"
                data-test="start-from-draft"
                @click="startFrom(note)"
              />
            </li>
          </ul>
        </div>

        <form v-if="canAssess && acceptable.length" class="space-y-3 border-t border-surface-200 pt-4 dark:border-surface-800" data-test="assess-form" @submit.prevent="assess">
          <h3 class="font-semibold">Accept the risk</h3>
          <div class="space-y-1">
            <label for="assess-rationale" class="text-sm font-medium">Why it's acceptable</label>
            <Textarea
              id="assess-rationale"
              v-model="rationale"
              rows="3"
              class="w-full"
              auto-resize
              placeholder="Not reachable from our code, mitigated by…, or needed with no fix yet."
              data-test="rationale"
            />
          </div>
          <div class="flex flex-wrap items-end gap-3">
            <div class="space-y-1">
              <label for="assess-days" class="text-sm font-medium">For how many days</label>
              <InputNumber v-model="days" input-id="assess-days" :min="1" :max="180" show-buttons class="w-36" />
            </div>
            <Button type="submit" label="Accept the risk" icon="pi pi-check" :loading="recording" data-test="assess" />
          </div>
          <p v-if="startedFrom" class="text-xs text-surface-500" data-test="started-from">
            Started from {{ drafter(startedFrom) }}'s draft. The audit trail keeps the draft and your assessment apart, and says whether you changed it.
          </p>
          <p class="text-xs text-surface-500">When it runs out, the version goes back to the sick pen until someone assesses it again.</p>
          <Message v-if="recordProblem" severity="error" :closable="false" data-test="assess-problem">{{ recordProblem }}</Message>
        </form>
        <Message v-if="recorded" severity="success" :closable="false" data-test="recorded">
          Risk accepted until {{ day(recorded.expiresAt) }}. Requests waiting on this version are checked again now.
        </Message>
      </div>
    </section>

    <section class="space-y-3" aria-labelledby="pen-heading">
      <h2 id="pen-heading" class="text-lg font-semibold">Quarantined</h2>
      <p v-if="!quarantined.length" class="rounded-xl border border-dashed border-surface-300 p-6 text-center text-surface-500 dark:border-surface-700" data-test="pen-empty">
        The sick pen is empty.
      </p>
      <ul v-else class="divide-y divide-surface-100 rounded-lg border border-surface-200 dark:divide-surface-800 dark:border-surface-800" data-test="pen">
        <li v-for="v in quarantined" :key="`${v.ecosystem}/${v.name}@${v.version}`" data-test="pen-item" :data-purl="`pkg:${v.ecosystem}/${v.name}@${v.version}`" class="flex flex-wrap items-baseline gap-x-3 gap-y-1 px-3 py-2 text-sm">
          <span class="font-mono">{{ v.name }}@{{ v.version }}</span>
          <span class="text-xs text-surface-500">{{ v.ecosystem }} · {{ ago(v.updatedAt) }}</span>
          <button type="button" class="text-xs text-primary-700 underline dark:text-primary-300" @click="check(`pkg:${v.ecosystem}/${v.name}@${v.version}`)">Check</button>
          <button type="button" class="text-xs text-primary-700 underline dark:text-primary-300" :aria-expanded="fixing === `pkg:${v.ecosystem}/${v.name}@${v.version}`" @click="toggleFix(`pkg:${v.ecosystem}/${v.name}@${v.version}`)">Fix path</button>
          <span v-if="v.reason" class="w-full text-surface-600 dark:text-surface-300">{{ v.reason }}</span>
          <FixPathPanel v-if="fixing === `pkg:${v.ecosystem}/${v.name}@${v.version}`" :purl="`pkg:${v.ecosystem}/${v.name}@${v.version}`" class="w-full" />
        </li>
      </ul>
    </section>

    <section class="space-y-3" aria-labelledby="assessments-heading">
      <h2 id="assessments-heading" class="text-lg font-semibold">Risk assessments</h2>
      <p v-if="!assessments.length" class="text-sm text-surface-500">None yet.</p>
      <ul v-else class="space-y-2" data-test="assessments">
        <li v-for="a in assessments" :key="a.id" class="rounded-lg border border-surface-200 px-3 py-2 text-sm dark:border-surface-800">
          <div class="flex flex-wrap items-center gap-2">
            <span class="font-mono">{{ a.purl }}</span>
            <Tag :severity="a.live ? 'success' : 'secondary'" :value="a.live ? `Until ${day(a.expiresAt)}` : `Ran out ${day(a.expiresAt)}`" />
            <span class="text-xs text-surface-500">{{ a.assessedBy }} · {{ ago(a.at) }} · {{ a.advisoryIds.join(', ') }}</span>
          </div>
          <p v-if="a.draftedBy" class="mt-1 text-xs text-surface-500" data-test="drafted-by">
            From {{ a.draftedBy }}'s draft, {{ a.asDrafted ? 'unchanged' : 'changed by ' + a.assessedBy }}.
          </p>
          <p class="mt-1 text-surface-700 dark:text-surface-200">{{ a.rationale }}</p>
        </li>
      </ul>
    </section>
  </div>
</template>
