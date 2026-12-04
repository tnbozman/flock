<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import Message from 'primevue/message'
import Tag from 'primevue/tag'
import DecisionPanel from '../components/DecisionPanel.vue'
import NotesPanel from '../components/NotesPanel.vue'
import RequestTree from '../components/RequestTree.vue'
import { describeError } from '../api/client'
import type { RequestDetail, RequestSummary } from '../api/types'
import { api } from '../auth/useAuth'
import { ago, describeRequest, requestStatuses, tiers } from '../requests'

const queue = ref<RequestSummary[]>([])
const mine = ref(new Set<string>())
const selectedId = ref<string | null>(null)
const selected = ref<RequestDetail | null>(null)
const loading = ref(true)
const problem = ref<string | null>(null)
const lastDecision = ref<RequestDetail | null>(null)
const panel = ref<InstanceType<typeof DecisionPanel> | null>(null)

const index = computed(() => queue.value.findIndex((r) => r.id === selectedId.value))

async function load() {
  loading.value = true
  problem.value = null
  try {
    const [waiting, own] = await Promise.all([
      api.get<RequestSummary[]>('/api/v1/review/queue'),
      api.get<RequestSummary[]>('/api/v1/requests?status=Pending&mine=true'),
    ])
    queue.value = waiting
    mine.value = new Set(own.map((r) => r.id))
    const first = waiting[0]
    if (first && !waiting.some((r) => r.id === selectedId.value)) await select(first.id)
    if (!waiting.length) selected.value = null
  } catch (error) {
    problem.value = describeError(error)
  } finally {
    loading.value = false
  }
}

async function select(id: string) {
  selectedId.value = id
  try {
    const detail = await api.get<RequestDetail>(`/api/v1/requests/${id}`)
    if (selectedId.value === id) selected.value = detail
  } catch (error) {
    problem.value = describeError(error)
  }
}

async function decided(detail: RequestDetail) {
  lastDecision.value = detail
  const next = queue.value[index.value + 1] ?? queue.value[index.value - 1]
  queue.value = queue.value.filter((r) => r.id !== detail.summary.id)
  selected.value = null
  if (next) await select(next.id)
  else selectedId.value = null
}

function move(step: number) {
  const next = queue.value[index.value + step]
  if (next) void select(next.id)
}

function onKey(event: KeyboardEvent) {
  const target = event.target as HTMLElement | null
  if (event.ctrlKey || event.metaKey || event.altKey) return
  if (target && (target.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(target.tagName))) return
  if (event.key === 'j') move(1)
  else if (event.key === 'k') move(-1)
  else if (event.key === 'a') void panel.value?.approve()
  else if (event.key === 'r') {
    event.preventDefault()
    panel.value?.focusReason()
  } else return
}

onMounted(() => {
  window.addEventListener('keydown', onKey)
  void load()
})
onBeforeUnmount(() => window.removeEventListener('keydown', onKey))
</script>

<template>
  <div class="space-y-6">
    <header class="space-y-1">
      <h1 class="text-2xl font-semibold">Review</h1>
      <p class="text-surface-600 dark:text-surface-300">Who joins the flock. Each request is a whole tree: approve it all, or turn it away with a way forward.</p>
    </header>

    <Message v-if="problem" severity="error" :closable="false">{{ problem }}</Message>
    <Message v-if="lastDecision" severity="success" :closable="true" data-test="decided" @close="lastDecision = null">
      {{ lastDecision.summary.project }}: {{ requestStatuses[lastDecision.summary.status].label.toLowerCase() }}.
      <RouterLink :to="`/requests/${lastDecision.summary.id}`" class="underline">See the request</RouterLink>
    </Message>

    <p v-if="!loading && !queue.length" class="rounded-xl border border-dashed border-surface-300 p-8 text-center text-surface-500 dark:border-surface-700" data-test="empty">
      Nothing waiting. The flock is quiet.
    </p>

    <div v-if="queue.length" class="grid gap-6 lg:grid-cols-[18rem_1fr]">
      <nav aria-label="Waiting for review">
        <ul class="space-y-2" data-test="queue">
          <li v-for="request in queue" :key="request.id">
            <button
              type="button"
              class="w-full rounded-lg border px-3 py-2 text-left"
              :class="request.id === selectedId ? 'border-primary-400 bg-primary-50 dark:bg-primary-950' : 'border-surface-200 hover:bg-surface-50 dark:border-surface-800 dark:hover:bg-surface-800'"
              :aria-current="request.id === selectedId"
              data-test="queue-item"
              @click="select(request.id)"
            >
              <span class="block font-medium">{{ request.project }}</span>
              <span class="block text-xs text-surface-500"><template v-if="request.teamName">{{ request.teamName }} · </template>{{ request.requestedByName }} · {{ ago(request.submittedAt) }}</span>
              <span class="mt-1 block text-xs">{{ describeRequest(request) }}</span>
              <Tag v-if="request.blockedCount" severity="danger" value="Blocked" class="mt-1" />
              <Tag v-else-if="request.needsAssessmentCount" severity="danger" value="Needs assessment" class="mt-1" data-test="needs-assessment" />
              <Tag v-else-if="mine.has(request.id)" severity="secondary" value="Yours" class="mt-1" />
              <Tag v-else-if="request.tier" :severity="tiers[request.tier].severity" :value="tiers[request.tier].label" class="mt-1" />
            </button>
          </li>
        </ul>
      </nav>

      <div v-if="selected" class="space-y-5">
        <div class="space-y-1">
          <h2 class="text-lg font-semibold">{{ selected.summary.project }}</h2>
          <p class="text-sm text-surface-500">
            {{ selected.summary.ecosystem }}<template v-if="selected.summary.teamName"> · for {{ selected.summary.teamName }}</template> · asked by {{ selected.summary.requestedByName }} {{ ago(selected.summary.submittedAt) }} · {{ describeRequest(selected.summary) }}
          </p>
          <blockquote class="border-l-4 border-surface-300 pl-3 text-surface-700 dark:border-surface-600 dark:text-surface-200">{{ selected.summary.justification }}</blockquote>
        </div>
        <DecisionPanel ref="panel" :request="selected" :own-request="mine.has(selected.summary.id)" shortcuts @decided="decided" />
        <RequestTree :request="selected" />
        <NotesPanel :request-id="selected.summary.id" />
      </div>
    </div>
  </div>
</template>
