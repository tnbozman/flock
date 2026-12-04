<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import Button from 'primevue/button'
import Message from 'primevue/message'
import Tag from 'primevue/tag'
import { useRoute } from 'vue-router'
import ApplicationStatusPanel from '../components/ApplicationStatusPanel.vue'
import GroupForm from '../components/GroupForm.vue'
import { describeError } from '../api/client'
import type { Group, GroupInput, TeamSummary } from '../api/types'
import { api, useAuth } from '../auth/useAuth'
import { criticalities, groupTree } from '../groups'
import { ago } from '../requests'

const auth = useAuth()
const route = useRoute()
const administers = computed(() => auth.permissions.value.includes('flock.administer'))
const recordsReleases = computed(() => auth.permissions.value.includes('flock.sbom.write'))

const groups = ref<Group[]>([])
const teams = ref<TeamSummary[]>([])
const problem = ref<string | null>(null)
const open = ref<string | null>(null)
/** The group being edited, or 'new' while creating one. */
const editing = ref<string | null>(null)
const saving = ref(false)
const formProblem = ref<string | null>(null)

const tree = computed(() => groupTree(groups.value))
const editingGroup = computed(() => groups.value.find((g) => g.key === editing.value) ?? null)
const criticality = (value: string) => criticalities.find((c) => c.value === value) ?? criticalities[1]!

async function load() {
  problem.value = null
  try {
    ;[groups.value, teams.value] = await Promise.all([api.get<Group[]>('/api/v1/groups'), api.get<TeamSummary[]>('/api/v1/teams')])
  } catch (error) {
    problem.value = describeError(error)
  }
}

function edit(key: string | null) {
  formProblem.value = null
  editing.value = key
}

async function save(input: GroupInput) {
  saving.value = true
  formProblem.value = null
  try {
    const saved = editingGroup.value
      ? await api.put<Group>(`/api/v1/groups/${encodeURIComponent(editingGroup.value.key)}`, input)
      : await api.post<Group>('/api/v1/groups', input)
    editing.value = null
    await load()
    open.value = saved.key
  } catch (error) {
    formProblem.value = describeError(error)
  } finally {
    saving.value = false
  }
}

async function remove(group: Group) {
  problem.value = null
  try {
    await api.delete(`/api/v1/groups/${encodeURIComponent(group.key)}`)
    await load()
  } catch (error) {
    problem.value = describeError(error)
  }
}

onMounted(async () => {
  await load()
  // A notification links here with ?app=<key> to open that application.
  const app = route.query.app
  if (typeof app === 'string' && groups.value.some((g) => g.key === app)) open.value = app
})
</script>

<template>
  <div class="space-y-8">
    <header class="flex flex-wrap items-end justify-between gap-4">
      <div class="space-y-1">
        <p class="text-sm font-medium text-primary-700 dark:text-primary-100">Pens within the fold</p>
        <h1 class="text-2xl font-semibold">Groups</h1>
        <p class="text-surface-600 dark:text-surface-300">
          Applications gather the projects that ship as one product; portfolios gather applications. Requests, Insights and evidence report by them.
        </p>
      </div>
      <Button v-if="administers && editing !== 'new'" label="New group" icon="pi pi-plus" data-test="new-group" @click="edit('new')" />
    </header>

    <Message v-if="problem" severity="error" :closable="false" data-test="problem">{{ problem }}</Message>

    <section v-if="editing === 'new'" class="rounded-xl border border-surface-200 p-5 dark:border-surface-800" aria-label="New group">
      <GroupForm :groups="groups" :teams="teams" :administers="administers" :saving="saving" :problem="formProblem" @save="save" @cancel="edit(null)" />
    </section>

    <p v-if="!groups.length && !problem" class="text-sm text-surface-500" data-test="no-groups">
      No groups yet.<template v-if="administers"> Create an application for each product, and portfolios for the business units that own them.</template>
    </p>
    <ul class="divide-y divide-surface-100 rounded-xl border border-surface-200 dark:divide-surface-800 dark:border-surface-800" data-test="groups">
      <li v-for="{ group, depth } in tree" :key="group.key" data-test="group-row" :data-key="group.key">
        <button
          type="button"
          class="flex w-full flex-wrap items-center gap-3 py-3 pr-4 text-left hover:bg-surface-50 dark:hover:bg-surface-800"
          :style="{ paddingLeft: `${1 + depth * 1.5}rem` }"
          :aria-expanded="open === group.key"
          @click="open = open === group.key ? null : group.key"
        >
          <i :class="group.kind === 'portfolio' ? 'pi pi-folder' : 'pi pi-th-large'" aria-hidden="true" />
          <span class="flex-1">
            <span class="block font-medium" data-test="group-name">{{ group.name }}</span>
            <span class="block text-xs text-surface-500">
              {{ group.key }} · {{ group.kind }}<template v-if="group.owner"> · {{ group.owner.name }}</template> ·
              {{ group.allProjects.length }} {{ group.allProjects.length === 1 ? 'project' : 'projects' }}
            </span>
          </span>
          <Tag v-if="group.internetFacing" severity="contrast" icon="pi pi-globe" value="Internet-facing" />
          <Tag :severity="criticality(group.criticality).severity" :value="criticality(group.criticality).label" data-test="criticality" />
        </button>
        <div v-if="open === group.key && editing !== group.key" class="space-y-3 pb-4 text-sm" :style="{ paddingLeft: `${3 + depth * 1.5}rem` }" data-test="group-details">
          <p v-if="group.environments.length">Deploys to {{ group.environments.join(', ') }}.</p>
          <div v-if="group.kind === 'application'" class="grid gap-3 sm:grid-cols-2">
            <div>
              <h3 class="text-xs font-medium text-surface-500">Projects</h3>
              <ul class="font-mono text-xs" data-test="projects">
                <li v-for="project in group.projects" :key="project">{{ project }}</li>
                <li v-if="!group.projects.length" class="font-sans text-surface-500">None yet.</li>
              </ul>
            </div>
            <div>
              <h3 class="text-xs font-medium text-surface-500">Repositories</h3>
              <ul class="font-mono text-xs">
                <li v-for="repository in group.repositories" :key="repository">{{ repository }}</li>
                <li v-if="!group.repositories.length" class="font-sans text-surface-500">None yet.</li>
              </ul>
            </div>
          </div>
          <p v-else class="text-surface-600 dark:text-surface-300">Counts {{ group.allProjects.join(', ') || 'no projects yet' }}.</p>
          <ApplicationStatusPanel v-if="group.kind === 'application'" :group="group" :can-record="recordsReleases && group.canManage" />
          <p class="text-xs text-surface-500">Last changed by {{ group.updatedBy }} {{ ago(group.updatedAt) }}.</p>
          <div v-if="group.canManage" class="flex gap-2">
            <Button label="Edit" icon="pi pi-pencil" size="small" severity="secondary" data-test="edit-group" @click="edit(group.key)" />
            <Button v-if="administers" label="Delete" icon="pi pi-trash" size="small" severity="danger" text data-test="delete-group" @click="remove(group)" />
          </div>
        </div>
        <div v-if="editing === group.key" class="pb-4 pr-4" :style="{ paddingLeft: `${3 + depth * 1.5}rem` }">
          <GroupForm :group="group" :groups="groups" :teams="teams" :administers="administers" :saving="saving" :problem="formProblem" @save="save" @cancel="edit(null)" />
        </div>
      </li>
    </ul>
  </div>
</template>
