<script setup lang="ts">
import { computed, ref } from 'vue'
import Avatar from 'primevue/avatar'
import Button from 'primevue/button'
import Drawer from 'primevue/drawer'
import FlockMark from '../components/FlockMark.vue'
import NavList from '../components/NavList.vue'
import NotificationBell from '../components/NotificationBell.vue'
import { useAuth } from '../auth/useAuth'
import { visibleNavigation } from '../nav'

const auth = useAuth()
const menuOpen = ref(false)
const items = computed(() => visibleNavigation(auth.permissions.value))
const initials = computed(() =>
  (auth.profile.value?.displayName ?? '?')
    .split(/\s+/)
    .map((part) => part[0])
    .join('')
    .slice(0, 2)
    .toUpperCase(),
)
</script>

<template>
  <div class="flex min-h-screen">
    <aside
      class="hidden w-64 shrink-0 flex-col gap-6 border-r border-surface-200 bg-surface-0 p-4 lg:flex print:hidden dark:border-surface-800 dark:bg-surface-900"
    >
      <RouterLink to="/" class="px-2"><FlockMark /></RouterLink>
      <NavList :items="items" />
    </aside>

    <Drawer v-model:visible="menuOpen" header="flock" class="lg:hidden">
      <NavList :items="items" @navigate="menuOpen = false" />
    </Drawer>

    <div class="flex min-w-0 flex-1 flex-col">
      <header
        class="flex items-center gap-3 border-b border-surface-200 bg-surface-0 px-4 py-3 print:hidden dark:border-surface-800 dark:bg-surface-900"
      >
        <Button icon="pi pi-bars" text rounded aria-label="Open navigation" class="lg:hidden" @click="menuOpen = true" />
        <RouterLink to="/" class="lg:hidden"><FlockMark /></RouterLink>
        <div class="ml-auto flex items-center gap-3">
          <NotificationBell v-if="auth.permissions.value.includes('flock.read')" />
          <div class="hidden text-right text-sm sm:block">
            <div class="font-medium" data-test="user-name">{{ auth.profile.value?.displayName }}</div>
            <div class="text-surface-500">{{ auth.profile.value?.email }}</div>
          </div>
          <Avatar :label="initials" shape="circle" class="bg-primary-100! text-primary-800!" />
          <Button icon="pi pi-sign-out" text rounded aria-label="Sign out" title="Sign out" data-test="sign-out" @click="auth.signOut()" />
        </div>
      </header>

      <main class="mx-auto w-full max-w-5xl flex-1 px-4 py-8 sm:px-6">
        <RouterView />
      </main>
    </div>
  </div>
</template>
