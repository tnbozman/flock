<script setup lang="ts">
import type { NavItem } from '../nav'

defineProps<{ item: NavItem }>()
</script>

<template>
  <section class="space-y-3" data-test="coming-soon">
    <p class="text-sm font-medium text-primary-700 dark:text-primary-100">{{ item.story }}</p>
    <h1 class="text-2xl font-semibold">{{ item.label }}</h1>
    <p class="max-w-prose text-surface-600 dark:text-surface-300">
      This part of flock arrives in sprint {{ item.arrives }}. The sign-in and roles that guard it are already in place.
    </p>
  </section>
</template>
