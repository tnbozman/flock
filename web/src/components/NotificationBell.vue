<script setup lang="ts">
import { onBeforeUnmount, onMounted } from 'vue'
import { inbox, refreshInbox } from '../notifications'

const props = withDefaults(defineProps<{ every?: number }>(), { every: 60_000 })

let timer: ReturnType<typeof setInterval> | undefined

async function refresh() {
  try {
    await refreshInbox()
  } catch {
    // The bell stays quiet; the notifications page says what went wrong.
  }
}

onMounted(() => {
  void refresh()
  timer = setInterval(refresh, props.every)
})
onBeforeUnmount(() => clearInterval(timer))
</script>

<template>
  <RouterLink
    to="/notifications"
    class="relative inline-flex h-10 w-10 items-center justify-center rounded-full text-surface-600 hover:bg-surface-100 dark:text-surface-300 dark:hover:bg-surface-800"
    :aria-label="inbox.unread ? `Notifications, ${inbox.unread} unread` : 'Notifications'"
    :title="inbox.unread ? `${inbox.unread} unread` : 'Notifications'"
    data-test="notifications-bell"
  >
    <i class="pi pi-bell" aria-hidden="true" />
    <span
      v-if="inbox.unread"
      class="absolute -top-0.5 -right-0.5 min-w-5 rounded-full bg-red-600 px-1 text-center text-xs leading-5 font-semibold text-white"
      data-test="unread-count"
      >{{ inbox.unread > 99 ? '99+' : inbox.unread }}</span
    >
  </RouterLink>
</template>
