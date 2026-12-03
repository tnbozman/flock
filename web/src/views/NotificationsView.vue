<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import Button from 'primevue/button'
import Message from 'primevue/message'
import { describeError } from '../api/client'
import type { NotificationView } from '../api/types'
import { inbox, isInternal, kindOf, markRead, refreshInbox } from '../notifications'
import { ago } from '../requests'

const router = useRouter()
const problem = ref<string | null>(null)
const loading = ref(true)
const marking = ref(false)
const items = computed(() => inbox.value.items)

async function load() {
  problem.value = null
  try {
    await refreshInbox()
  } catch (error) {
    problem.value = describeError(error)
  } finally {
    loading.value = false
  }
}

async function mark(ids?: string[]) {
  marking.value = true
  problem.value = null
  try {
    await markRead(ids)
  } catch (error) {
    problem.value = describeError(error)
  } finally {
    marking.value = false
  }
}

async function open(n: NotificationView) {
  if (!n.read) await mark([n.id])
  if (!n.link) return
  if (isInternal(n.link)) await router.push(n.link)
  else window.open(n.link, '_blank', 'noopener,noreferrer')
}

onMounted(load)
</script>

<template>
  <div class="space-y-6">
    <header class="flex flex-wrap items-end justify-between gap-4">
      <div class="space-y-1">
        <h1 class="text-2xl font-semibold">Notifications</h1>
        <p class="text-surface-600 dark:text-surface-300">
          What happened to the flock that you should know about: your requests decided, your versions quarantined or lost upstream, and anything your
          role looks after.
        </p>
      </div>
      <Button
        v-if="inbox.unread"
        label="Mark all read"
        icon="pi pi-check"
        severity="secondary"
        :loading="marking"
        data-test="mark-all-read"
        @click="mark()"
      />
    </header>

    <Message v-if="problem" severity="error" :closable="false" data-test="problem">{{ problem }}</Message>
    <p
      v-if="!loading && !items.length"
      class="rounded-xl border border-dashed border-surface-300 p-6 text-center text-surface-500 dark:border-surface-700"
      data-test="none"
    >
      All quiet in the flock.
    </p>
    <ul v-else class="space-y-2" data-test="notifications">
      <li
        v-for="n in items"
        :key="n.id"
        data-test="notification"
        :data-kind="n.kind"
        :data-read="n.read"
        class="flex gap-3 rounded-xl border p-4"
        :class="n.read ? 'border-surface-200 dark:border-surface-800' : 'border-primary-300 bg-primary-50/40 dark:border-primary-700 dark:bg-primary-950/30'"
      >
        <i :class="[kindOf(n).icon, 'mt-1']" aria-hidden="true" />
        <div class="min-w-0 flex-1 space-y-1">
          <div class="flex flex-wrap items-baseline gap-x-2">
            <span class="font-medium" data-test="notification-title">{{ n.title }}</span>
            <span v-if="!n.read" class="text-xs font-semibold text-primary-700 dark:text-primary-300">New</span>
          </div>
          <p class="text-sm text-surface-700 dark:text-surface-200">{{ n.body }}</p>
          <p class="text-xs text-surface-500">{{ ago(n.createdAt) }}<span v-if="n.forRole"> · for your role</span></p>
        </div>
        <div class="flex shrink-0 flex-col items-end gap-1">
          <Button v-if="n.link" label="Open" size="small" text data-test="open" @click="open(n)" />
          <Button v-if="!n.read" label="Mark read" size="small" text severity="secondary" data-test="mark-read" @click="mark([n.id])" />
        </div>
      </li>
    </ul>
  </div>
</template>
