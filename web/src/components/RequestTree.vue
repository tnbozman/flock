<script setup lang="ts">
import { computed } from 'vue'
import Tag from 'primevue/tag'
import type { ItemVerdict, RequestDetail } from '../api/types'
import { verdicts } from '../requests'

const props = defineProps<{ request: RequestDetail }>()

/** Blocked first, then what needs deciding, then what's already in the flock. */
const order: ItemVerdict[] = ['HashMismatch', 'MissingUpstream', 'Quarantined', 'PreviouslyRejected', 'New', 'InFlock']
const groups = computed(() =>
  order
    .map((verdict) => ({
      verdict,
      label: verdicts[verdict],
      items: props.request.items
        .filter((item) => item.verdict === verdict)
        .sort((a, b) => Number(b.direct) - Number(a.direct) || a.name.localeCompare(b.name)),
    }))
    .filter((group) => group.items.length > 0),
)
</script>

<template>
  <div class="space-y-5">
    <section v-for="group in groups" :key="group.verdict" :data-test="`group-${group.verdict}`">
      <h3 class="mb-2 flex items-center gap-2 text-sm font-semibold">
        <Tag :severity="group.label.severity" :icon="group.label.icon" :value="group.label.label" />
        <span class="text-surface-500">{{ group.items.length }} · {{ group.label.story }}</span>
      </h3>
      <ul class="divide-y divide-surface-100 rounded-lg border border-surface-200 dark:divide-surface-800 dark:border-surface-800">
        <li v-for="item in group.items" :key="item.purl" class="flex flex-wrap items-baseline gap-x-3 gap-y-1 px-3 py-2 text-sm">
          <span class="font-mono">{{ item.name }}@{{ item.version }}</span>
          <span v-if="item.direct" class="rounded bg-primary-50 px-1.5 text-xs text-primary-800 dark:bg-primary-900 dark:text-primary-100">direct</span>
          <span v-if="item.development" class="rounded bg-surface-100 px-1.5 text-xs text-surface-600 dark:bg-surface-800 dark:text-surface-300">dev</span>
          <span v-if="item.note" class="w-full text-surface-600 dark:text-surface-300">{{ item.note }}</span>
        </li>
      </ul>
    </section>
    <section v-if="request.skipped.length" data-test="skipped">
      <h3 class="mb-2 text-sm font-semibold text-surface-500">Not from the registry, so not part of this request</h3>
      <ul class="list-disc space-y-1 pl-5 text-sm text-surface-600 dark:text-surface-300">
        <li v-for="line in request.skipped" :key="line">{{ line }}</li>
      </ul>
    </section>
  </div>
</template>
