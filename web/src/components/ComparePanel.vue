<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import Message from 'primevue/message'
import Tag from 'primevue/tag'
import { describeError } from '../api/client'
import type { ContentFinding, FileChange, VersionComparison } from '../api/types'
import { api } from '../auth/useAuth'

/**
 * What changed inside a package since the version before it. flock reads both archives in memory, checks them
 * against their hashes, and keeps nothing: the answer is file names, sizes and findings, never a file's text.
 */
const props = defineProps<{ purl: string }>()

const comparison = ref<VersionComparison | null>(null)
const problem = ref<string | null>(null)

/** What each finding means, in words a reviewer can act on. */
const findings: Record<string, string> = {
  'install-script-added': 'New install script: runs on install',
  'install-script-changed': 'Install script changed',
  'network-endpoint': 'New network address',
  'process-spawn': 'Starts other programs',
  'dynamic-code': 'Runs code built at run time',
  'encoded-payload': 'Long encoded blob',
  'secret-access': 'Reads credentials or environment secrets',
  'native-binary': 'New native binary',
  'native-binary-changed': 'Native binary changed',
  'text-addresses-ai': 'Text that addresses an AI',
}

const describe = (finding: ContentFinding) => findings[finding.code] ?? finding.code

function size(bytes: number | null | undefined): string {
  if (bytes == null) return '–'
  if (bytes < 1024) return `${bytes} B`
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`
  return `${(bytes / 1024 / 1024).toFixed(1)} MB`
}

function change(file: FileChange): string {
  if (file.before == null) return `added, ${size(file.after)}`
  if (file.after == null) return `removed, was ${size(file.before)}`
  return `${size(file.before)} → ${size(file.after)}`
}

const files = computed(() =>
  comparison.value ? [...comparison.value.added, ...comparison.value.changed, ...comparison.value.removed] : [],
)
const more = computed(() => {
  const c = comparison.value
  return c ? c.addedCount + c.changedCount + c.removedCount - files.value.length : 0
})

onMounted(async () => {
  try {
    comparison.value = await api.get<VersionComparison>(`/api/v1/compare?purl=${encodeURIComponent(props.purl)}`)
  } catch (error) {
    problem.value = describeError(error)
  }
})
</script>

<template>
  <div class="space-y-2 rounded-lg border border-surface-200 bg-surface-50 p-3 text-sm dark:border-surface-800 dark:bg-surface-900" data-test="compare">
    <Message v-if="problem" severity="warn" :closable="false" data-test="compare-problem">{{ problem }}</Message>
    <p v-else-if="!comparison" class="text-surface-500">Reading both versions…</p>
    <template v-else>
      <p class="font-medium" data-test="compare-summary">
        Since {{ comparison.from.purl.split('@').pop() }}{{ comparison.from.approved ? ' (in the flock)' : '' }}:
        {{ comparison.addedCount }} added, {{ comparison.changedCount }} changed, {{ comparison.removedCount }} removed,
        {{ comparison.unchanged }} unchanged.
      </p>
      <ul v-if="comparison.findings.length" class="space-y-1" data-test="compare-findings">
        <li v-for="finding in comparison.findings" :key="finding.code + finding.path" class="flex flex-wrap items-center gap-2">
          <Tag :severity="finding.code === 'text-addresses-ai' || finding.code.startsWith('install-script') ? 'danger' : 'warn'" :value="describe(finding)" />
          <span class="font-mono text-xs">{{ finding.path }}</span>
          <span v-if="finding.detail" class="text-xs text-surface-500">{{ finding.detail }}</span>
        </li>
      </ul>
      <p v-else class="text-xs text-surface-500" data-test="compare-clean">Nothing in the added or changed files looks like an install script, network address, encoded blob or binary.</p>
      <details v-if="files.length" class="text-xs">
        <summary class="cursor-pointer text-surface-500">The files</summary>
        <ul class="mt-1 space-y-0.5 pl-3" data-test="compare-files">
          <li v-for="file in files" :key="file.path" class="font-mono">
            {{ file.path }} <span class="text-surface-500">{{ change(file) }}</span>
          </li>
          <li v-if="more > 0" class="text-surface-500">and {{ more }} more</li>
        </ul>
      </details>
      <p class="text-xs text-surface-500">flock read both archives in memory, checked their hashes, and kept nothing.</p>
    </template>
  </div>
</template>
