<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import Button from 'primevue/button'
import InputText from 'primevue/inputtext'
import Message from 'primevue/message'
import Textarea from 'primevue/textarea'
import { describeError } from '../api/client'
import type { RequestDetail } from '../api/types'
import { api } from '../auth/useAuth'
import { blocking, isExactPurl, needingAssessment, toDecide } from '../requests'

const props = defineProps<{ request: RequestDetail; ownRequest?: boolean; shortcuts?: boolean }>()
const emit = defineEmits<{ decided: [RequestDetail] }>()

const reason = ref('')
const alternative = ref('')
const busy = ref<'approve' | 'reject' | null>(null)
const problem = ref<string | null>(null)
const reasonInput = ref<{ $el: HTMLElement } | null>(null)

watch(
  () => props.request.summary.id,
  () => {
    reason.value = ''
    alternative.value = ''
    problem.value = null
  },
)

const blocked = computed(() => blocking(props.request.items))
const deciding = computed(() => toDecide(props.request.items))
const red = computed(() => needingAssessment(props.request.items))
const canApprove = computed(() => !props.ownRequest && blocked.value.length === 0 && red.value.length === 0 && deciding.value.length > 0)

async function approve() {
  if (!canApprove.value) return
  await decide('approve', { reason: reason.value.trim() || null })
}

async function reject() {
  if (!reason.value.trim()) {
    problem.value = 'Say why, so the requester knows what to do next.'
    focusReason()
    return
  }
  if (alternative.value.trim() && !isExactPurl(alternative.value)) {
    problem.value = 'An alternative is a package URL with a version, like pkg:npm/dayjs@1.11.13.'
    return
  }
  await decide('reject', { reason: reason.value.trim(), alternative: alternative.value.trim() || null })
}

async function decide(action: 'approve' | 'reject', body: object) {
  busy.value = action
  problem.value = null
  try {
    emit('decided', await api.post<RequestDetail>(`/api/v1/review/${props.request.summary.id}/${action}`, body))
  } catch (error) {
    problem.value = describeError(error)
  } finally {
    busy.value = null
  }
}

function focusReason() {
  reasonInput.value?.$el.focus()
}

defineExpose({ approve, focusReason })
</script>

<template>
  <section class="space-y-3 rounded-xl border border-surface-200 bg-surface-0 p-4 dark:border-surface-800 dark:bg-surface-900" aria-labelledby="decide-heading">
    <h2 id="decide-heading" class="font-semibold">Decide on the whole tree</h2>
    <p class="text-sm text-surface-600 dark:text-surface-300">
      Approving adds {{ deciding.length }} {{ deciding.length === 1 ? 'version' : 'versions' }} to the flock at the hashes upstream serves
      today. Rejecting turns them away, with your reason shown to anyone who tries to install them.
    </p>
    <Message v-if="ownRequest" severity="info" :closable="false">You asked for this one, so another reviewer has to decide.</Message>
    <Message v-else-if="blocked.length" severity="warn" :closable="false" data-test="blocked">
      {{ blocked.length }} {{ blocked.length === 1 ? 'version' : 'versions' }} can't join the flock as they are, so the tree can't be approved.
      Reject it with a way forward, or ask for a vet check.
    </Message>
    <Message v-else-if="red.length" severity="error" :closable="false" data-test="needs-assessment">
      {{ red.length }} {{ red.length === 1 ? 'version has' : 'versions have' }} a severe advisory, so a cyber lead has to assess the risk
      before anyone can approve. The tree joins on its own once they do, if nothing else needs a decision.
    </Message>
    <div class="space-y-1">
      <label for="decision-reason" class="text-sm font-medium">Reason <span class="font-normal text-surface-500">(needed to reject)</span></label>
      <Textarea id="decision-reason" ref="reasonInput" v-model="reason" rows="2" class="w-full" auto-resize />
    </div>
    <div class="space-y-1">
      <label for="decision-alternative" class="text-sm font-medium">Use instead <span class="font-normal text-surface-500">(optional, when rejecting)</span></label>
      <InputText id="decision-alternative" v-model="alternative" placeholder="pkg:npm/dayjs@1.11.13" class="w-full font-mono" autocomplete="off" />
    </div>
    <Message v-if="problem" severity="error" :closable="false" data-test="problem">{{ problem }}</Message>
    <div class="flex flex-wrap gap-2">
      <Button label="Approve tree" icon="pi pi-check" :disabled="!canApprove" :loading="busy === 'approve'" data-test="approve" @click="approve" />
      <Button label="Reject" icon="pi pi-ban" severity="danger" outlined :disabled="ownRequest" :loading="busy === 'reject'" data-test="reject" @click="reject" />
    </div>
    <p v-if="shortcuts" class="text-xs text-surface-500">Keys: <kbd>a</kbd> approve · <kbd>r</kbd> write a reason · <kbd>j</kbd>/<kbd>k</kbd> next and previous</p>
  </section>
</template>
