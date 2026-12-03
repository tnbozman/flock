<script setup lang="ts">
import { onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import Message from 'primevue/message'
import { session, useAuth } from '../auth/useAuth'

const router = useRouter()
const error = ref<string | null>(null)

onMounted(async () => {
  try {
    const returnTo = await session.completeSignIn()
    await useAuth().refresh()
    await router.replace(returnTo)
  } catch {
    error.value = "Sign-in didn't complete. It may have been cancelled or taken too long."
  }
})
</script>

<template>
  <main class="grid min-h-screen place-items-center px-4">
    <div class="max-w-sm space-y-4 text-center">
      <template v-if="error">
        <Message severity="error" :closable="false">{{ error }}</Message>
        <RouterLink to="/signin" class="text-primary-700 underline dark:text-primary-100">Back to sign-in</RouterLink>
      </template>
      <p v-else class="text-surface-500" aria-live="polite">Counting you into the flock…</p>
    </div>
  </main>
</template>
