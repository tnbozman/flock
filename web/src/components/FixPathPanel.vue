<script setup lang="ts">
import { onMounted, ref } from 'vue'
import Button from 'primevue/button'
import Message from 'primevue/message'
import Tag from 'primevue/tag'
import { describeError } from '../api/client'
import type { FixPath, FixStanding, Reachability } from '../api/types'
import { api } from '../auth/useAuth'

const props = defineProps<{ purl: string }>()

const path = ref<FixPath | null>(null)
const problem = ref<string | null>(null)
const copied = ref(false)

const standings: Record<FixStanding, { label: string; severity: string }> = {
  InFlock: { label: 'In the flock', severity: 'success' },
  Requested: { label: 'Waiting for review', severity: 'info' },
  NotRequested: { label: 'Not asked for yet', severity: 'warn' },
  Blocked: { label: 'Blocked too', severity: 'danger' },
}

const exposure: Record<Reachability, { label: string; severity: string }> = {
  Direct: { label: 'Shipped directly', severity: 'danger' },
  Transitive: { label: 'Shipped through another package', severity: 'warn' },
  DevelopmentOnly: { label: 'Development only', severity: 'secondary' },
  Unknown: { label: 'Use unknown', severity: 'secondary' },
}

async function copy(command: string) {
  try {
    await navigator.clipboard.writeText(command)
    copied.value = true
  } catch {
    copied.value = false
  }
}

onMounted(async () => {
  try {
    path.value = await api.get<FixPath>(`/api/v1/advisories/fix-path?purl=${encodeURIComponent(props.purl)}`)
  } catch (error) {
    problem.value = describeError(error)
  }
})
</script>

<template>
  <div class="space-y-2 rounded-lg border border-surface-200 bg-surface-50 p-3 text-sm dark:border-surface-800 dark:bg-surface-900" data-test="fix-path" :data-kind="path?.kind">
    <Message v-if="problem" severity="error" :closable="false">{{ problem }}</Message>
    <p v-else-if="!path" class="text-surface-500">Working out the way out…</p>
    <template v-else>
      <p class="font-medium" data-test="fix-summary">{{ path.summary }}</p>
      <div v-if="path.command" class="flex items-center gap-2">
        <code class="flex-1 overflow-x-auto whitespace-nowrap rounded bg-surface-0 px-2 py-1 dark:bg-surface-950" data-test="fix-command">{{ path.command }}</code>
        <Button :icon="copied ? 'pi pi-check' : 'pi pi-copy'" text rounded size="small" :aria-label="copied ? 'Copied' : 'Copy the command'" @click="copy(path.command)" />
      </div>
      <div class="flex flex-wrap items-center gap-2 text-xs">
        <Tag v-if="path.standing" :severity="standings[path.standing].severity" :value="standings[path.standing].label" data-test="fix-standing" />
        <Tag :severity="exposure[path.reachability].severity" :value="exposure[path.reachability].label" data-test="fix-reachability" />
        <span class="text-surface-600 dark:text-surface-300">{{ path.reachabilityNote }}</span>
      </div>
      <ul v-if="path.advisories.length" class="space-y-0.5 text-xs text-surface-600 dark:text-surface-300" data-test="fix-advisories">
        <li v-for="a in path.advisories" :key="a.id">
          <span class="font-mono">{{ a.id }}</span>
          <span v-if="a.severe" class="font-semibold text-red-700 dark:text-red-400"> · severe</span>
          <span v-if="a.fixedIn"> · fixed in {{ a.fixedIn }}</span>
          <span v-else> · no fix yet</span>
          <span v-if="a.in.length"> · in {{ a.in.join('; ') }}</span>
        </li>
      </ul>
    </template>
  </div>
</template>
