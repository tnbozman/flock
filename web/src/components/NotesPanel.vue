<script setup lang="ts">
import { computed, onMounted, ref, watch } from 'vue'
import { RouterLink } from 'vue-router'
import Button from 'primevue/button'
import Message from 'primevue/message'
import Tag from 'primevue/tag'
import Textarea from 'primevue/textarea'
import { describeError } from '../api/client'
import type { Note } from '../api/types'
import { api, useAuth } from '../auth/useAuth'
import { ago } from '../requests'

/**
 * Notes on a request or a package version, below flock's own evidence: what agents (labelled) and people found.
 * Shown as plain text, never HTML, so a note can't put anything on the page but words. A note decides nothing.
 */
const props = defineProps<{ requestId?: string; purl?: string }>()

const auth = useAuth()
const notes = ref<Note[]>([])
const text = ref('')
const busy = ref(false)
const problem = ref<string | null>(null)
const query = computed(() => (props.requestId ? `request=${encodeURIComponent(props.requestId)}` : `purl=${encodeURIComponent(props.purl ?? '')}`))

async function load() {
  problem.value = null
  try {
    notes.value = await api.get<Note[]>(`/api/v1/notes?${query.value}`)
  } catch (error) {
    notes.value = []
    problem.value = describeError(error)
  }
}

async function add() {
  if (!text.value.trim()) return
  busy.value = true
  problem.value = null
  try {
    await api.post<Note>('/api/v1/notes', props.requestId ? { requestId: props.requestId, text: text.value } : { purl: props.purl, text: text.value })
    text.value = ''
    await load()
  } catch (error) {
    problem.value = describeError(error)
  } finally {
    busy.value = false
  }
}

onMounted(load)
watch(query, load)
</script>

<template>
  <section class="space-y-3" aria-labelledby="notes-heading" data-test="notes">
    <h3 id="notes-heading" class="font-semibold">Notes</h3>
    <p v-if="!notes.length && !problem" class="text-sm text-surface-500" data-test="no-notes">No notes yet. Agents and people can add what they found here; a note never decides.</p>
    <ul v-if="notes.length" class="space-y-3">
      <li
        v-for="note in notes"
        :key="note.id"
        class="rounded-lg border px-3 py-2"
        :class="note.agent ? 'border-sky-200 bg-sky-50 dark:border-sky-900 dark:bg-sky-950' : 'border-surface-200 dark:border-surface-800'"
        data-test="note"
        :data-agent="note.agent"
      >
        <div class="flex flex-wrap items-center gap-2 text-xs text-surface-500">
          <Tag v-if="note.agent" severity="info" icon="pi pi-sparkles" value="Agent" data-test="agent-label" />
          <span v-if="note.agent" data-test="note-author">{{ note.agentName }}, for {{ note.authorName }}</span>
          <span v-else data-test="note-author">{{ note.authorName }}</span>
          <span>· {{ ago(note.createdAt) }}</span>
        </div>
        <p class="mt-1 whitespace-pre-line break-words text-sm" data-test="note-text">{{ note.text }}</p>
        <p v-if="note.evidence.length" class="mt-1 text-xs text-surface-500">Cites {{ note.evidence.join(', ') }}</p>
        <div v-if="note.draft" class="mt-2 rounded border border-dashed border-sky-300 px-2 py-1 text-xs dark:border-sky-800" data-test="note-draft">
          <span class="font-medium">Draft risk assessment</span>: accept {{ note.draft.advisoryIds.join(', ') }} for {{ note.draft.days }} days. It decides nothing;
          <RouterLink :to="{ path: '/advisories', query: { purl: note.purl ?? undefined } }" class="underline" data-test="draft-link">a cyber lead can start from it</RouterLink>.
        </div>
      </li>
    </ul>
    <Message v-if="problem" severity="warn" :closable="false">{{ problem }}</Message>
    <form v-if="auth.can('flock.note')" class="space-y-2" @submit.prevent="add">
      <label for="note-text" class="sr-only">Add a note</label>
      <Textarea id="note-text" v-model="text" rows="2" auto-resize :maxlength="4000" class="w-full" placeholder="Add a note for the people who decide" />
      <Button type="submit" label="Add note" icon="pi pi-comment" size="small" outlined :loading="busy" :disabled="!text.trim()" />
    </form>
  </section>
</template>
