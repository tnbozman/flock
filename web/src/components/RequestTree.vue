<script setup lang="ts">
import { computed, ref } from 'vue'
import Tag from 'primevue/tag'
import type { ItemVerdict, RequestDetail } from '../api/types'
import { lanes, tiers, verdicts } from '../requests'
import { useAuth } from '../auth/useAuth'
import ComparePanel from './ComparePanel.vue'

const { can } = useAuth()

/** The file names in a version's manifest (Maven), as flock hashed them. */
function filesOf(manifest: string | null | undefined): { name: string; sha256: string }[] {
  return (manifest ?? '')
    .split('\n')
    .filter((line) => line.trim().length > 0)
    .map((line) => {
      const [name = '', sha256 = ''] = line.split(' ')
      return { name, sha256: sha256.replace('sha256:', '') }
    })
}

function percent(epss: number): string {
  return `${Math.round(epss * 100)}%`
}

const props = defineProps<{ request: RequestDetail }>()

/** Versions waiting for a decision can be compared with the one before; images aren't archives flock can compare. */
const comparable = (item: RequestDetail['items'][number]) =>
  ['New', 'Quarantined', 'PreviouslyRejected'].includes(item.verdict) && !item.purl.startsWith('pkg:oci/') && !item.purl.startsWith('pkg:docker/')
const comparing = ref<string | null>(null)
const toggleCompare = (purl: string) => (comparing.value = comparing.value === purl ? null : purl)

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
          <template v-if="item.evidence">
            <Tag
              :severity="tiers[item.evidence.tier].severity"
              :icon="tiers[item.evidence.tier].icon"
              :value="tiers[item.evidence.tier].label"
              :title="tiers[item.evidence.tier].story"
              :data-test="`tier-${item.name}`"
            />
            <span class="text-xs text-surface-500">{{ lanes[item.evidence.lane] }}</span>
            <RouterLink
              v-if="item.evidence.tier === 'Red' && can('flock.assess')"
              :to="{ path: '/advisories', query: { purl: item.purl } }"
              class="text-xs text-primary-700 underline dark:text-primary-300"
              :data-test="`assess-${item.name}`"
            >Assess the risk</RouterLink>
          </template>
          <button
            v-if="comparable(item)"
            type="button"
            class="text-xs text-primary-700 underline dark:text-primary-300"
            :aria-expanded="comparing === item.purl"
            :data-test="`compare-${item.name}`"
            @click="toggleCompare(item.purl)"
          >What changed</button>
          <span v-if="item.note" class="w-full text-surface-600 dark:text-surface-300">{{ item.note }}</span>
          <details v-if="item.files" class="w-full text-xs" :data-test="`files-${item.name}`">
            <summary class="cursor-pointer text-surface-500">
              {{ filesOf(item.files).length }} {{ filesOf(item.files).length === 1 ? 'file' : 'files' }}, each hashed by flock and checked against upstream's checksums
            </summary>
            <ul class="mt-1 space-y-0.5 pl-3">
              <li v-for="file in filesOf(item.files)" :key="file.name" class="font-mono">
                {{ file.name }} <span class="text-surface-500" :title="`sha256 ${file.sha256}`">sha256 {{ file.sha256.slice(0, 12) }}…</span>
              </li>
            </ul>
          </details>
          <ul v-if="item.evidence?.signals.length" class="w-full space-y-0.5 text-xs" :data-test="`signals-${item.name}`">
            <li v-for="signal in item.evidence.signals" :key="signal.code + signal.message" class="flex items-baseline gap-1.5">
              <i :class="[tiers[signal.level].icon, signal.level === 'Red' ? 'text-red-600' : signal.level === 'Amber' ? 'text-amber-600' : 'text-green-600']" aria-hidden="true" />
              <span>{{ signal.message }}</span>
            </li>
          </ul>
          <ul v-if="item.evidence?.advisories.length" class="w-full space-y-0.5 text-xs" :data-test="`advisories-${item.name}`">
            <li v-for="advisory in item.evidence.advisories" :key="advisory.id">
              <a :href="advisory.url" target="_blank" rel="noopener noreferrer" class="font-mono underline">{{ advisory.id }}</a>
              · {{ advisory.severity.toLowerCase() }}
              <span v-if="advisory.malicious" class="font-semibold text-red-700">· malware</span>
              <span v-if="advisory.knownExploited" class="font-semibold text-red-700">· known exploited</span>
              <span v-if="advisory.epss != null">· EPSS {{ percent(advisory.epss) }}</span>
              <span v-if="advisory.fixedIn.length">· fixed in {{ advisory.fixedIn.join(', ') }}</span>
              <span v-if="advisory.acceptedBy" class="text-green-700">· accepted by {{ advisory.acceptedBy }}</span>
              <span v-if="advisory.in?.length" class="block pl-3 text-surface-500">in {{ advisory.in.join('; ') }}</span>
            </li>
          </ul>
          <ComparePanel v-if="comparing === item.purl" :purl="item.purl" class="w-full" />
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
