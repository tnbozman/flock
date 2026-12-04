<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import Button from 'primevue/button'
import Message from 'primevue/message'
import Select from 'primevue/select'
import Tag from 'primevue/tag'
import { describeError } from '../api/client'
import type { EvidenceReport, Group } from '../api/types'
import { api } from '../auth/useAuth'
import { productOrder, reportCsv } from '../evidenceReport'
import { loadGroups } from '../groups'

/** One check as the public catalogue describes it. */
interface CatalogueCheck {
  id: string
  title: string
  leavesOut: string
}

const route = useRoute()
const router = useRouter()

const report = ref<EvidenceReport | null>(null)
const catalogue = ref<Record<string, CatalogueCheck>>({})
const groups = ref<Group[]>([])
const scope = ref<string | null>(typeof route.query.group === 'string' ? route.query.group : null)
const period = ref(30)
const problem = ref<string | null>(null)
const loading = ref(false)

const periods = [
  { label: 'Last 30 days', value: 30 },
  { label: 'Last 90 days', value: 90 },
]
const scopeOptions = computed(() => [
  { label: 'All of flock', value: null },
  ...groups.value.filter((g) => g.kind === 'portfolio' || g.kind === 'application').map((g) => ({ label: `${g.name} (${g.kind})`, value: g.key })),
])
const products = computed(() => [...(report.value?.products ?? [])].sort(productOrder))
const titles = computed(() => Object.fromEntries(Object.values(catalogue.value).map((c) => [c.id, c.title])))
const title = (id: string) => catalogue.value[id]?.title ?? id.replace(/^supplychain\./, '').replace(/[._]/g, ' ')
const accepted = computed(() =>
  Object.entries(report.value?.portfolio.acceptedByCriticality ?? {})
    .map(([criticality, count]) => `${count} on ${criticality}`)
    .join(', '),
)
const outcomeSeverity = { pass: 'success', fail: 'danger', manual: 'secondary' } as const

/** The first day of the period: the server ends it yesterday. */
function from(days: number): string {
  const day = new Date()
  day.setUTCDate(day.getUTCDate() - days)
  return day.toISOString().slice(0, 10)
}

async function load() {
  loading.value = true
  problem.value = null
  try {
    const query = new URLSearchParams()
    if (period.value !== 30) query.set('from', from(period.value))
    if (scope.value) query.set('group', scope.value)
    report.value = await api.get<EvidenceReport>(`/api/v1/evidence/report${query.size ? `?${query}` : ''}`)
  } catch (error) {
    report.value = null
    problem.value = describeError(error)
  } finally {
    loading.value = false
  }
}

async function changeScope() {
  await router.replace({ query: scope.value ? { group: scope.value } : {} })
  await load()
}

function print() {
  window.print()
}

function downloadCsv() {
  if (!report.value) return
  const link = document.createElement('a')
  link.href = URL.createObjectURL(new Blob([reportCsv(report.value, titles.value)], { type: 'text/csv' }))
  link.download = `flock-report-${report.value.scope.key ?? 'flock'}-${report.value.from}-to-${report.value.to}.csv`
  link.click()
  URL.revokeObjectURL(link.href)
}

onMounted(async () => {
  try {
    const [found, all] = await Promise.all([api.get<{ checks: CatalogueCheck[] }>('/api/v1/evidence/catalogue'), loadGroups()])
    catalogue.value = Object.fromEntries(found.checks.map((c) => [c.id, c]))
    groups.value = all
  } catch (error) {
    problem.value = describeError(error)
  }
  await load()
})
</script>

<template>
  <div class="space-y-8">
    <header class="space-y-1">
      <p class="text-sm font-medium text-primary-700 dark:text-primary-100">Proof of care</p>
      <h1 class="text-2xl font-semibold">
        Supply chain report<template v-if="report?.scope.name">: {{ report.scope.name }}</template>
      </h1>
      <p v-if="report" class="text-surface-600 dark:text-surface-300" data-test="report-period">
        {{ report.from }} to {{ report.to }}, from flock's sealed days. Generated {{ report.generatedAt.slice(0, 16).replace('T', ' ') }} UTC; not signed itself (the
        days are).
      </p>
    </header>

    <div class="flex flex-wrap items-end gap-3 print:hidden">
      <div class="space-y-1">
        <label for="report-period" class="text-xs text-surface-500">Period</label>
        <Select v-model="period" input-id="report-period" aria-label="Period" :options="periods" option-label="label" option-value="value" class="w-44" @change="load" />
      </div>
      <div class="space-y-1">
        <label for="report-scope" class="text-xs text-surface-500">For</label>
        <Select v-model="scope" input-id="report-scope" aria-label="For" :options="scopeOptions" option-label="label" option-value="value" class="w-56" @change="changeScope" />
      </div>
      <span class="flex-1" />
      <Button label="Print" icon="pi pi-print" severity="secondary" :disabled="!report" data-test="print" @click="print" />
      <Button label="Download CSV" icon="pi pi-download" severity="secondary" :disabled="!report" data-test="download-csv" @click="downloadCsv" />
    </div>

    <Message v-if="problem" severity="error" :closable="false" data-test="problem">{{ problem }}</Message>

    <template v-if="report">
      <section class="space-y-2" aria-labelledby="continuity-heading" data-test="continuity">
        <h2 id="continuity-heading" class="font-semibold">Evidence kept</h2>
        <p v-if="report.continuity.expected === 0" class="text-sm">
          <Tag severity="secondary" value="No day sealed yet" />
          <span class="ml-2 text-surface-600 dark:text-surface-300">flock seals each day once it is over, when a signing key is configured.</span>
        </p>
        <p v-else-if="!report.continuity.missing.length && !report.continuity.brokenLinks.length" class="text-sm">
          <Tag severity="success" icon="pi pi-lock" :value="`All ${report.continuity.expected} days sealed and signed`" />
          <span class="ml-2 text-surface-600 dark:text-surface-300">each linked to the day before, so an auditor can check none is missing.</span>
        </p>
        <template v-else>
          <p class="text-sm">
            <Tag severity="danger" icon="pi pi-exclamation-triangle" :value="`${report.continuity.sealed} of ${report.continuity.expected} days sealed`" />
          </p>
          <p v-if="report.continuity.missing.length" class="text-sm">Not sealed: {{ report.continuity.missing.join(', ') }}.</p>
          <p v-if="report.continuity.brokenLinks.length" class="text-sm">Not linked to the sealed day before them: {{ report.continuity.brokenLinks.join(', ') }}.</p>
        </template>
      </section>

      <section class="space-y-3" aria-labelledby="products-heading">
        <h2 id="products-heading" class="font-semibold">Products</h2>
        <Message v-if="report.productsUnavailable" severity="warn" :closable="false" data-test="products-unavailable">{{ report.productsUnavailable }}</Message>
        <template v-else>
          <p class="text-sm" data-test="portfolio">
            {{ report.portfolio.withinWindow }} of {{ report.portfolio.applications }} applications have every fix inside its patch window<template
              v-if="report.portfolio.oldestOverdueDays !== null"
              >; the latest fix is {{ report.portfolio.oldestOverdueDays }} days past its window</template
            >.<template v-if="accepted"> Accepted risks: {{ accepted }}.</template>
          </p>
          <div v-if="products.length" class="overflow-x-auto">
            <table class="w-full text-left text-sm" data-test="products">
              <thead class="text-xs text-surface-500">
                <tr>
                  <th class="py-1 pr-3">Product</th>
                  <th class="pr-3">Criticality</th>
                  <th class="pr-3">Patching</th>
                  <th class="pr-3">Waiting</th>
                  <th class="pr-3">No fix</th>
                  <th class="pr-3">Accepted</th>
                  <th>Unsupported</th>
                </tr>
              </thead>
              <tbody class="divide-y divide-surface-100 dark:divide-surface-800">
                <tr v-for="product in products" :key="product.key" data-test="report-product" :data-key="product.key">
                  <td class="py-2 pr-3">
                    <span class="block font-medium">{{ product.name }}</span>
                    <span class="text-xs text-surface-500">{{ product.key }}{{ product.internetFacing ? ' · internet-facing' : '' }}{{ product.source === 'lockfile' ? ' · from lockfiles' : '' }}</span>
                  </td>
                  <td class="pr-3 capitalize">{{ product.criticality }}</td>
                  <td class="pr-3">
                    <Tag v-if="product.overdue" severity="danger" :value="`${product.overdue} late, ${product.oldestOverdueDays} days late`" />
                    <Tag v-else severity="success" value="Within window" />
                  </td>
                  <td class="pr-3">{{ product.inWindow }}</td>
                  <td class="pr-3">{{ product.noFix }}</td>
                  <td class="pr-3">{{ product.accepted }}</td>
                  <td>{{ product.unsupported }}</td>
                </tr>
              </tbody>
            </table>
          </div>
          <p v-else class="text-sm text-surface-500">No applications in this scope. Register them under Groups.</p>
        </template>
      </section>

      <section class="space-y-3" aria-labelledby="report-checks-heading">
        <h2 id="report-checks-heading" class="font-semibold">Controls, day by day</h2>
        <p class="text-sm text-surface-600 dark:text-surface-300">
          How many days each check passed, failed or was attested outside flock. Each check covers only part of a control: what it leaves to people is
          beside it.
        </p>
        <table class="w-full text-left text-sm" data-test="report-checks">
          <thead class="text-xs text-surface-500">
            <tr>
              <th class="py-1 pr-3">Check</th>
              <th class="pr-3">Passed</th>
              <th class="pr-3">Failed</th>
              <th class="pr-3">Attested</th>
              <th>Last failed</th>
            </tr>
          </thead>
          <tbody class="divide-y divide-surface-100 dark:divide-surface-800">
            <tr v-for="check in report.checks" :key="check.id" data-test="report-check" :data-id="check.id">
              <td class="py-2 pr-3">
                <span class="block font-medium">{{ title(check.id) }}</span>
                <span v-if="catalogue[check.id]" class="block text-xs text-surface-500">Leaves to people: {{ catalogue[check.id]?.leavesOut }}</span>
              </td>
              <td class="pr-3">{{ check.passed }}</td>
              <td class="pr-3"><Tag v-if="check.failed" :severity="outcomeSeverity.fail" :value="String(check.failed)" /><template v-else>0</template></td>
              <td class="pr-3">{{ check.manual }}</td>
              <td>
                <template v-if="check.lastFailed">
                  {{ check.lastFailed }}<span class="block text-xs text-surface-500">{{ check.lastFailedObservation }}</span>
                </template>
              </td>
            </tr>
          </tbody>
        </table>
      </section>
    </template>
    <p v-else-if="loading" class="text-sm text-surface-500">Working out the report…</p>
  </div>
</template>
