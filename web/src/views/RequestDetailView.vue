<script setup lang="ts">
import { onMounted, ref, watch } from 'vue'
import Message from 'primevue/message'
import Tag from 'primevue/tag'
import NotesPanel from '../components/NotesPanel.vue'
import RequestTree from '../components/RequestTree.vue'
import { describeError } from '../api/client'
import type { RequestDetail } from '../api/types'
import { api } from '../auth/useAuth'
import { applicationsByProject, loadGroups } from '../groups'
import { ago, describeRequest, requestStatuses } from '../requests'

const props = defineProps<{ id: string }>()
const request = ref<RequestDetail | null>(null)
const problem = ref<string | null>(null)
const applications = ref(new Map<string, string[]>())

async function load() {
  problem.value = null
  try {
    request.value = await api.get<RequestDetail>(`/api/v1/requests/${props.id}`)
  } catch (error) {
    request.value = null
    problem.value = describeError(error)
  }
}

onMounted(async () => {
  await load()
  applications.value = applicationsByProject(await loadGroups())
})
watch(() => props.id, load)
</script>

<template>
  <div class="space-y-6">
    <RouterLink to="/requests" class="text-sm text-primary-700 hover:underline dark:text-primary-300"><i class="pi pi-arrow-left text-xs" aria-hidden="true" /> Requests</RouterLink>
    <Message v-if="problem" severity="error" :closable="false">{{ problem }}</Message>
    <template v-if="request">
      <header class="space-y-2">
        <div class="flex flex-wrap items-center gap-3">
          <h1 class="text-2xl font-semibold">{{ request.summary.project }}</h1>
          <Tag
            :severity="requestStatuses[request.summary.status].severity"
            :icon="requestStatuses[request.summary.status].icon"
            :value="requestStatuses[request.summary.status].label"
            data-test="status"
          />
          <Tag v-for="application in applications.get(request.summary.project) ?? []" :key="application" severity="secondary" icon="pi pi-th-large" :value="application" data-test="application" />
        </div>
        <p class="text-sm text-surface-500">
          {{ request.summary.ecosystem }}<template v-if="request.summary.teamName"> · for {{ request.summary.teamName }}</template> · asked by {{ request.summary.requestedByName }} {{ ago(request.summary.submittedAt) }} · {{ describeRequest(request.summary) }}
        </p>
        <blockquote class="border-l-4 border-surface-300 pl-3 text-surface-700 dark:border-surface-600 dark:text-surface-200">{{ request.summary.justification }}</blockquote>
      </header>

      <Message
        v-if="request.decidedAt"
        :severity="request.summary.status === 'Approved' ? 'success' : 'warn'"
        :closable="false"
        data-test="decision"
      >
        {{ request.summary.status === 'Approved' ? 'Approved' : 'Rejected' }} by {{ request.decidedByName }} {{ ago(request.decidedAt) }}<span v-if="request.decisionReason">: {{ request.decisionReason }}</span>
      </Message>
      <Message v-else-if="request.summary.status === 'Pending' && request.summary.needsAssessmentCount" severity="error" :closable="false" data-test="needs-assessment">
        Waiting for a cyber lead: {{ request.summary.needsAssessmentCount }}
        {{ request.summary.needsAssessmentCount === 1 ? 'version has' : 'versions have' }} a severe advisory. Their risk assessment releases it,
        or use a fixed version instead.
      </Message>
      <Message v-else-if="request.summary.status === 'Pending'" severity="info" :closable="false">
        Waiting for a reviewer. Once it's approved, the same install works through flock.
      </Message>

      <RequestTree :request="request" />
      <NotesPanel :request-id="request.summary.id" />
    </template>
  </div>
</template>
