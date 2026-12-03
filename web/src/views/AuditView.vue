<script setup lang="ts">
import { onMounted, ref } from 'vue'
import Button from 'primevue/button'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Select from 'primevue/select'
import { describeError } from '../api/client'
import type { AuditEntry, AuditPage } from '../api/types'
import { api } from '../auth/useAuth'
import { ago } from '../requests'

/** Kinds of event, by the prefix of their type. */
const kinds = [
  { label: 'Everything', value: '' },
  { label: 'Requests', value: 'flock.intake.' },
  { label: 'Reviews and review policy', value: 'flock.review.' },
  { label: 'The flock’s versions', value: 'flock.catalogue.' },
  { label: 'Advisories and assessments', value: 'flock.advisories.' },
  { label: 'The gate and the head count', value: 'flock.gateway.' },
  { label: 'People and teams', value: 'flock.identity.' },
]

const type = ref('')
const actor = ref('')
const subject = ref('')
const entries = ref<AuditEntry[]>([])
const next = ref<number | null>(null)
const loading = ref(false)
const problem = ref<string | null>(null)
const open = ref<string | null>(null)

function query(before?: number | null): string {
  const params = new URLSearchParams()
  if (type.value) params.set('type', type.value)
  if (actor.value.trim()) params.set('actor', actor.value.trim())
  if (subject.value.trim()) params.set('subject', subject.value.trim())
  if (before) params.set('before', String(before))
  const text = params.toString()
  return text ? `?${text}` : ''
}

async function load(more = false) {
  loading.value = true
  problem.value = null
  try {
    const page = await api.get<AuditPage>(`/api/v1/insights/audit${query(more ? next.value : null)}`)
    entries.value = more ? [...entries.value, ...page.entries] : page.entries
    next.value = page.next
  } catch (error) {
    problem.value = describeError(error)
  } finally {
    loading.value = false
  }
}

async function download() {
  problem.value = null
  try {
    const csv = await api.text(`/api/v1/insights/audit.csv${query()}`)
    const link = document.createElement('a')
    link.href = URL.createObjectURL(new Blob([csv], { type: 'text/csv' }))
    link.download = 'flock-audit.csv'
    link.click()
    URL.revokeObjectURL(link.href)
  } catch (error) {
    problem.value = describeError(error)
  }
}

const when = (iso: string) => new Date(iso).toLocaleString()

onMounted(() => load())
</script>

<template>
  <div class="space-y-6">
    <header class="space-y-1">
      <p class="text-sm font-medium text-primary-700 dark:text-primary-100">The shepherd’s log</p>
      <h1 class="text-2xl font-semibold">Audit trail</h1>
      <p class="text-surface-600 dark:text-surface-300">
        Everything that changed the flock, who did it and when, recorded as it happened. Nothing here can be edited.
      </p>
    </header>

    <form class="flex flex-wrap items-end gap-3" data-test="filters" @submit.prevent="load()">
      <label class="space-y-1 text-sm">
        <span class="block font-medium">What</span>
        <Select v-model="type" :options="kinds" option-label="label" option-value="value" input-id="audit-type" class="w-64" data-test="type" />
      </label>
      <label class="space-y-1 text-sm" for="audit-actor">
        <span class="block font-medium">Who</span>
        <InputText id="audit-actor" v-model="actor" placeholder="A name" data-test="actor" />
      </label>
      <label class="space-y-1 text-sm" for="audit-subject">
        <span class="block font-medium">About</span>
        <InputText id="audit-subject" v-model="subject" placeholder="A request id or package URL" class="w-80" data-test="subject" />
      </label>
      <Button type="submit" label="Show" icon="pi pi-filter" :loading="loading" data-test="apply" />
      <Button type="button" label="Download CSV" icon="pi pi-download" severity="secondary" data-test="download" @click="download" />
    </form>

    <Message v-if="problem" severity="error" :closable="false" data-test="problem">{{ problem }}</Message>

    <p v-if="!loading && !entries.length" class="text-sm text-surface-500" data-test="empty">Nothing matches.</p>
    <ol class="divide-y divide-surface-100 rounded-xl border border-surface-200 dark:divide-surface-800 dark:border-surface-800" data-test="entries">
      <li v-for="entry in entries" :key="entry.id" class="px-4 py-3" data-test="entry" :data-type="entry.type">
        <button type="button" class="flex w-full items-start gap-3 text-left" :aria-expanded="open === entry.id" @click="open = open === entry.id ? null : entry.id">
          <i :class="open === entry.id ? 'pi pi-chevron-down' : 'pi pi-chevron-right'" class="mt-1 text-xs" aria-hidden="true" />
          <span class="flex-1">
            <span class="block" data-test="summary">{{ entry.summary }}</span>
            <span class="block text-xs text-surface-500">
              <span data-test="actor">{{ entry.actor }}</span> · <time :datetime="entry.occurredAt" :title="when(entry.occurredAt)">{{ ago(entry.occurredAt) }}</time> ·
              <code>{{ entry.type }}</code>
            </span>
          </span>
        </button>
        <dl v-if="open === entry.id" class="mt-2 grid grid-cols-[auto_1fr] gap-x-4 gap-y-1 pl-7 text-xs" data-test="details">
          <dt class="text-surface-500">When</dt>
          <dd>{{ when(entry.occurredAt) }}</dd>
          <dt class="text-surface-500">About</dt>
          <dd><code>{{ entry.subject }}</code></dd>
          <dt class="text-surface-500">Correlation id</dt>
          <dd><code>{{ entry.correlationId }}</code></dd>
          <dt class="text-surface-500">Event</dt>
          <dd><pre class="overflow-x-auto whitespace-pre-wrap">{{ JSON.stringify(entry.data, null, 2) }}</pre></dd>
        </dl>
      </li>
    </ol>
    <Button v-if="next" label="Older" severity="secondary" text :loading="loading" data-test="more" @click="load(true)" />
  </div>
</template>
