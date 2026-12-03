<script setup lang="ts">
import { computed } from 'vue'
import { useRoute } from 'vue-router'
import { grantedBy } from '../access'
import type { Permission } from '../api/types'
import { useAuth } from '../auth/useAuth'

const route = useRoute()
const auth = useAuth()

const from = computed(() => (typeof route.query.from === 'string' && route.query.from.startsWith('/') ? route.query.from : null))
const needs = computed(() => {
  const value = route.query.needs
  return typeof value === 'string' && value in grantedBy ? (value as Permission) : null
})
const roles = computed(() => (needs.value ? grantedBy[needs.value] : []))
</script>

<template>
  <section class="max-w-prose space-y-4" data-test="denied">
    <p class="text-sm font-medium text-primary-700 dark:text-primary-100">Not your pen</p>
    <h1 class="text-2xl font-semibold">You don't have access to this page</h1>
    <p class="text-surface-600 dark:text-surface-300">
      <template v-if="from"><code data-test="denied-path">{{ from }}</code> needs</template>
      <template v-else>This page needs</template>
      <template v-if="needs">
        <code>{{ needs }}</code>, which comes with
        <span v-for="(role, i) in roles" :key="role"><template v-if="i > 0">{{ i === roles.length - 1 ? ' or ' : ', ' }}</template><code>{{ role }}</code></span>.
      </template>
      <template v-else> a role you don't have.</template>
      Ask whoever runs flock if you need it.
    </p>
    <p class="text-sm text-surface-500" data-test="your-roles">
      Your roles: {{ auth.roles.value.length ? auth.roles.value.join(', ') : 'none yet' }}
    </p>
    <RouterLink to="/" class="text-primary-700 underline dark:text-primary-100">Back to the overview</RouterLink>
  </section>
</template>
