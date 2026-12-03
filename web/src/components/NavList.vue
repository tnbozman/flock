<script setup lang="ts">
import type { NavItem } from '../nav'

defineProps<{ items: NavItem[] }>()
defineEmits<{ navigate: [] }>()
</script>

<template>
  <nav aria-label="Main" data-test="nav">
    <ul class="space-y-1">
      <li v-for="item in items" :key="item.to">
        <RouterLink
          :to="item.to"
          data-test="nav-item"
          :data-nav="item.label"
          class="flex items-center gap-3 rounded-lg px-3 py-2 text-surface-700 hover:bg-surface-100 dark:text-surface-200 dark:hover:bg-surface-800"
          active-class="bg-primary-50! text-primary-800! dark:bg-primary-900! dark:text-primary-100!"
          :exact-active-class="item.to === '/' ? 'bg-primary-50! text-primary-800!' : undefined"
          @click="$emit('navigate')"
        >
          <i :class="item.icon" aria-hidden="true" />
          <span class="flex-1">
            <span class="block text-sm font-medium" data-test="nav-label">{{ item.label }}</span>
            <span class="block text-xs text-surface-500">{{ item.story }}</span>
          </span>
          <span
            v-if="item.arrives"
            class="rounded-full bg-surface-100 px-2 py-0.5 text-[0.65rem] text-surface-500 dark:bg-surface-800"
            :title="`Arrives in sprint ${item.arrives}`"
            data-test="nav-arrives"
            >S{{ item.arrives }}</span
          >
        </RouterLink>
      </li>
    </ul>
    <p v-if="!items.length" class="px-3 text-sm text-surface-500">Nothing here until you have a flock role.</p>
  </nav>
</template>
