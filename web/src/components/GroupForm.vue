<script setup lang="ts">
import { computed, ref } from 'vue'
import Button from 'primevue/button'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Select from 'primevue/select'
import SelectButton from 'primevue/selectbutton'
import Textarea from 'primevue/textarea'
import ToggleSwitch from 'primevue/toggleswitch'
import type { Group, GroupInput, GroupKind, TeamSummary } from '../api/types'
import { criticalities, splitList } from '../groups'

const props = defineProps<{
  /** The group being changed; none when creating. */
  group?: Group | null
  groups: Group[]
  teams: TeamSummary[]
  /** Admins change anything; a team lead changes their own team's application, but not its kind, portfolio or owner. */
  administers: boolean
  saving: boolean
  problem: string | null
}>()
const emit = defineEmits<{ save: [input: GroupInput]; cancel: [] }>()

const key = ref(props.group?.key ?? '')
const name = ref(props.group?.name ?? '')
const kind = ref<GroupKind>(props.group?.kind ?? 'application')
const parent = ref<string | null>(props.group?.parent ?? null)
const owner = ref<string | null>(props.group?.owner?.id ?? null)
const criticality = ref(props.group?.criticality ?? 'medium')
const internetFacing = ref(props.group?.internetFacing ?? false)
const environments = ref((props.group?.environments ?? []).join(', '))
const projects = ref((props.group?.projects ?? []).join('\n'))
const repositories = ref((props.group?.repositories ?? []).join('\n'))

const kinds = [
  { label: 'Application', value: 'application' },
  { label: 'Portfolio', value: 'portfolio' },
]
const portfolios = computed(() => [
  { label: 'None', value: null },
  ...props.groups.filter((g) => g.kind === 'portfolio' && g.key !== props.group?.key).map((g) => ({ label: g.name, value: g.key })),
])
const teamOptions = computed(() => [{ label: 'No team', value: null }, ...props.teams.map((t) => ({ label: t.name, value: t.id }))])
const locked = computed(() => !props.administers)

function submit() {
  emit('save', {
    ...(props.group ? {} : { key: key.value.trim() }),
    name: name.value.trim(),
    kind: kind.value,
    parent: parent.value,
    ownerTeamId: owner.value,
    criticality: criticality.value,
    internetFacing: internetFacing.value,
    environments: splitList(environments.value),
    projects: kind.value === 'application' ? splitList(projects.value) : [],
    repositories: kind.value === 'application' ? splitList(repositories.value) : [],
  })
}
</script>

<template>
  <form class="space-y-4" data-test="group-form" @submit.prevent="submit">
    <div class="grid gap-4 sm:grid-cols-2">
      <div class="space-y-1">
        <label for="group-key" class="text-sm font-medium">Key</label>
        <InputText id="group-key" v-model="key" :disabled="!!group" placeholder="APP-0042" class="w-full" autocomplete="off" />
        <p class="text-xs text-surface-500">Set once. Use the id your GRC platform knows it by, such as the asset's ref_id.</p>
      </div>
      <div class="space-y-1">
        <label for="group-name" class="text-sm font-medium">Name</label>
        <InputText id="group-name" v-model="name" placeholder="Payments" class="w-full" autocomplete="off" />
      </div>
      <div class="space-y-1">
        <span id="group-kind-label" class="text-sm font-medium">Kind</span>
        <SelectButton
          v-model="kind"
          :options="kinds"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          :disabled="locked"
          aria-labelledby="group-kind-label"
          data-test="group-kind"
        />
      </div>
      <div class="space-y-1">
        <label for="group-parent" class="text-sm font-medium">In portfolio</label>
        <Select v-model="parent" input-id="group-parent" aria-label="In portfolio" :options="portfolios" option-label="label" option-value="value" :disabled="locked" class="w-full" />
      </div>
      <div class="space-y-1">
        <label for="group-owner" class="text-sm font-medium">Owning team</label>
        <Select v-model="owner" input-id="group-owner" aria-label="Owning team" :options="teamOptions" option-label="label" option-value="value" :disabled="locked" class="w-full" />
        <p class="text-xs text-surface-500">Its team leads manage the application.</p>
      </div>
      <div class="space-y-1">
        <label for="group-criticality" class="text-sm font-medium">Criticality</label>
        <Select v-model="criticality" input-id="group-criticality" aria-label="Criticality" :options="criticalities" option-label="label" option-value="value" class="w-full" />
      </div>
      <div class="flex items-center gap-3">
        <ToggleSwitch v-model="internetFacing" input-id="group-internet" />
        <label for="group-internet" class="text-sm font-medium">Internet-facing</label>
      </div>
      <div class="space-y-1">
        <label for="group-environments" class="text-sm font-medium">Environments</label>
        <InputText id="group-environments" v-model="environments" placeholder="production, staging" class="w-full" autocomplete="off" />
      </div>
    </div>
    <div v-if="kind === 'application'" class="grid gap-4 sm:grid-cols-2">
      <div class="space-y-1">
        <label for="group-projects" class="text-sm font-medium">Projects</label>
        <Textarea id="group-projects" v-model="projects" rows="4" class="w-full font-mono text-xs" placeholder="payments-api" />
        <p class="text-xs text-surface-500">One per line, named as on requests. A shared project can be in several applications.</p>
      </div>
      <div class="space-y-1">
        <label for="group-repositories" class="text-sm font-medium">Repositories</label>
        <Textarea id="group-repositories" v-model="repositories" rows="4" class="w-full font-mono text-xs" placeholder="github.com/acme/payments-api" />
      </div>
    </div>
    <Message v-if="problem" severity="error" :closable="false" data-test="form-problem">{{ problem }}</Message>
    <div class="flex gap-2">
      <Button type="submit" :label="group ? 'Save' : 'Create group'" icon="pi pi-check" :loading="saving" data-test="save-group" />
      <Button type="button" label="Cancel" severity="secondary" text @click="emit('cancel')" />
    </div>
  </form>
</template>
