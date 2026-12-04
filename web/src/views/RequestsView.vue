<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import Button from 'primevue/button'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Select from 'primevue/select'
import SelectButton from 'primevue/selectbutton'
import Tag from 'primevue/tag'
import Textarea from 'primevue/textarea'
import { describeError } from '../api/client'
import type { RequestDetail, RequestSummary } from '../api/types'
import { api, useAuth } from '../auth/useAuth'
import { applicationsByProject, loadGroups } from '../groups'
import { ago, describeRequest, requestStatuses } from '../requests'

const auth = useAuth()
const router = useRouter()
const canRequest = computed(() => auth.permissions.value.includes('flock.request'))

/** What each ecosystem asks for, and how to make it. */
const ecosystems = {
  npm: {
    label: 'npm',
    file: 'package-lock.json',
    accept: '.json,application/json',
    how: 'Make the package-lock.json against the public registry with',
    command: 'npm install --package-lock-only --registry=https://registry.npmjs.org',
  },
  pypi: {
    label: 'PyPI',
    file: 'requirements.txt',
    accept: '.txt,text/plain',
    how: 'Make the requirements.txt against the public index with',
    command: 'pip-compile --generate-hashes --index-url=https://pypi.org/simple/ (or uv pip compile --generate-hashes)',
  },
  nuget: {
    label: 'NuGet',
    file: 'packages.lock.json',
    accept: '.json,application/json',
    how: 'Make the packages.lock.json against nuget.org with',
    command: 'dotnet restore --use-lock-file --source https://api.nuget.org/v3/index.json',
  },
  maven: {
    label: 'Maven',
    file: 'verification-metadata.xml, gradle.lockfile or pom list',
    accept: '.xml,.lockfile,.txt,text/plain,application/xml,text/xml',
    how: 'For Gradle, add gradle/verification-metadata.xml from',
    command:
      'gradle --write-verification-metadata sha256 build. For Maven, build once with an empty local repository and list its poms: mvn -Dmaven.repo.local=.flock-m2 verify && (cd .flock-m2 && find . -name "*.pom")',
  },
  oci: {
    label: 'Images',
    file: 'Image list',
    accept: '.txt,.yaml,.yml,text/plain,text/yaml',
    how: 'Add a Dockerfile, compose file, Kubernetes manifest or plain list that pins each image by digest. Find a digest with',
    command: 'docker buildx imagetools inspect nginx:1.27',
  },
} as const
type Ecosystem = keyof typeof ecosystems
const ecosystemOptions = (Object.keys(ecosystems) as Ecosystem[]).map((value) => ({ value, label: ecosystems[value].label }))

const ecosystem = ref<Ecosystem>('npm')
const wants = computed(() => ecosystems[ecosystem.value])
const project = ref('')
const justification = ref('')
const lockfile = ref('')
const lockfileName = ref<string | null>(null)
/** A request is for a team; its team leads decide it. Someone in several teams says which. */
const teams = computed(() => auth.profile.value?.teams ?? [])
const teamId = ref<string | null>(null)
const submitting = ref(false)
const problem = ref<string | null>(null)

const scope = ref<'mine' | 'all'>('mine')
const requests = ref<RequestSummary[]>([])
const listProblem = ref<string | null>(null)
/** The applications each project ships in, shown beside its requests. */
const applications = ref(new Map<string, string[]>())

async function pickFile(event: Event) {
  const file = (event.target as HTMLInputElement).files?.[0]
  if (!file) return
  lockfile.value = await file.text()
  lockfileName.value = file.name
}

async function submit() {
  if (!project.value.trim() || !justification.value.trim() || !lockfile.value.trim()) {
    problem.value = `Name the project, say why it needs these packages, and add its ${wants.value.file === 'Image list' ? 'image list' : ecosystem.value === 'maven' ? 'lockfile' : wants.value.file}.`
    return
  }
  if (teams.value.length > 1 && !teamId.value) {
    problem.value = 'Say which of your teams this request is for.'
    return
  }
  submitting.value = true
  problem.value = null
  try {
    const created = await api.post<RequestDetail>('/api/v1/requests', {
      ecosystem: ecosystem.value,
      project: project.value.trim(),
      justification: justification.value.trim(),
      lockfile: lockfile.value,
      ...(teams.value.length > 1 ? { teamId: teamId.value } : {}),
    })
    await router.push(`/requests/${created.summary.id}`)
  } catch (error) {
    problem.value = describeError(error)
  } finally {
    submitting.value = false
  }
}

async function load() {
  listProblem.value = null
  try {
    requests.value = await api.get<RequestSummary[]>(`/api/v1/requests${scope.value === 'mine' ? '?mine=true' : ''}`)
  } catch (error) {
    listProblem.value = describeError(error)
  }
}

onMounted(async () => {
  await load()
  applications.value = applicationsByProject(await loadGroups())
})
</script>

<template>
  <div class="space-y-8">
    <header class="space-y-1">
      <h1 class="text-2xl font-semibold">Requests</h1>
      <p class="text-surface-600 dark:text-surface-300">
        New arrivals. Hand flock a lockfile and it works out what's already in the flock, what needs a reviewer, and what can't come in.
      </p>
    </header>

    <section
      v-if="canRequest"
      class="space-y-4 rounded-xl border border-surface-200 bg-surface-0 p-5 dark:border-surface-800 dark:bg-surface-900"
      aria-labelledby="new-heading"
    >
      <div>
        <h2 id="new-heading" class="font-semibold">Ask for a project's packages</h2>
        <p class="text-sm text-surface-500" data-test="how">
          {{ wants.how }}
          <code class="text-xs">{{ wants.command }}</code>.
        </p>
      </div>
      <form class="space-y-3" @submit.prevent="submit">
        <SelectButton
          v-model="ecosystem"
          :options="ecosystemOptions"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          aria-label="Ecosystem"
          data-test="ecosystem"
        />
        <div class="grid gap-3 sm:grid-cols-2">
          <div class="space-y-1">
            <label for="project" class="text-sm font-medium">Project</label>
            <InputText id="project" v-model="project" placeholder="payments-web" class="w-full" autocomplete="off" />
          </div>
          <div class="space-y-1">
            <label for="lockfile" class="text-sm font-medium">{{ wants.file }}</label>
            <input
              id="lockfile"
              type="file"
              :accept="wants.accept"
              class="block w-full text-sm file:mr-3 file:rounded-md file:border-0 file:bg-primary-50 file:px-3 file:py-2 file:text-primary-800"
              @change="pickFile"
            />
            <span v-if="lockfileName" class="text-xs text-surface-500" data-test="lockfile-name">{{ lockfileName }}</span>
          </div>
        </div>
        <div v-if="teams.length > 1" class="space-y-1">
          <label for="team" class="text-sm font-medium">For which team?</label>
          <Select
            v-model="teamId"
            input-id="team"
            :options="teams"
            option-label="name"
            option-value="id"
            placeholder="Pick a team"
            class="w-full sm:w-72"
            data-test="team"
          />
        </div>
        <p v-else-if="teams.length === 1" class="text-sm text-surface-500" data-test="team-note">
          For <strong>{{ teams[0]!.name }}</strong>. Its team leads decide it.
        </p>
        <div class="space-y-1">
          <label for="justification" class="text-sm font-medium">Why does it need them?</label>
          <Textarea id="justification" v-model="justification" rows="2" class="w-full" auto-resize />
        </div>
        <details class="text-sm">
          <summary class="cursor-pointer text-surface-500">Or paste the lockfile</summary>
          <label for="lockfile-text" class="sr-only">Lockfile contents</label>
          <Textarea id="lockfile-text" v-model="lockfile" rows="6" class="mt-2 w-full font-mono text-xs" />
        </details>
        <Message v-if="problem" severity="error" :closable="false" data-test="problem">{{ problem }}</Message>
        <Button type="submit" label="Send for review" icon="pi pi-send" :loading="submitting" />
      </form>
    </section>

    <section class="space-y-3" aria-labelledby="list-heading">
      <div class="flex flex-wrap items-center justify-between gap-3">
        <h2 id="list-heading" class="font-semibold">{{ scope === 'mine' ? 'Your requests' : 'All requests' }}</h2>
        <SelectButton
          v-model="scope"
          :options="[{ label: 'Mine', value: 'mine' }, { label: 'Everyone', value: 'all' }]"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          aria-label="Whose requests"
          @change="load"
        />
      </div>
      <Message v-if="listProblem" severity="error" :closable="false">{{ listProblem }}</Message>
      <p v-else-if="!requests.length" class="text-sm text-surface-500" data-test="none">No requests yet.</p>
      <ul class="divide-y divide-surface-100 rounded-xl border border-surface-200 dark:divide-surface-800 dark:border-surface-800" data-test="requests">
        <li v-for="request in requests" :key="request.id">
          <RouterLink :to="`/requests/${request.id}`" class="flex flex-wrap items-center gap-3 px-4 py-3 hover:bg-surface-50 dark:hover:bg-surface-800">
            <span class="flex-1">
              <span class="block font-medium">{{ request.project }}</span>
              <span class="block text-xs text-surface-500"><template v-if="request.teamName">{{ request.teamName }} · </template>{{ request.requestedByName }} · {{ ago(request.submittedAt) }} · {{ describeRequest(request) }}</span>
            </span>
            <Tag v-for="application in applications.get(request.project) ?? []" :key="application" severity="secondary" icon="pi pi-th-large" :value="application" data-test="application" />
            <Tag :severity="requestStatuses[request.status].severity" :icon="requestStatuses[request.status].icon" :value="requestStatuses[request.status].label" />
          </RouterLink>
        </li>
      </ul>
    </section>
  </div>
</template>
