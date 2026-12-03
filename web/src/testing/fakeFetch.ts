import { vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import PrimeVue from 'primevue/config'
import { createMemoryHistory, createRouter } from 'vue-router'
import type { Component } from 'vue'

// jsdom has no ResizeObserver; PrimeVue's auto-resizing Textarea wants one.
globalThis.ResizeObserver ??= class {
  observe() {}
  unobserve() {}
  disconnect() {}
} as unknown as typeof ResizeObserver

// Nor matchMedia, which PrimeVue's Select asks for.
window.matchMedia ??= ((query: string) =>
  ({ matches: false, media: query, addEventListener() {}, removeEventListener() {}, addListener() {}, removeListener() {} }) as unknown as MediaQueryList)

export interface Call {
  method: string
  url: string
  body?: unknown
}

type Answer = unknown | ((call: Call) => unknown)

/**
 * Stubs fetch with answers keyed by "METHOD /path" (the query string is part of the path).
 * An answer is a JSON body, or a {status, body} pair via {@link problem}. Unknown routes are 404s.
 */
export function fakeFetch(answers: Record<string, Answer>) {
  const calls: Call[] = []
  vi.stubGlobal(
    'fetch',
    vi.fn(async (url: string, init?: RequestInit) => {
      const call: Call = { method: init?.method ?? 'GET', url, body: init?.body ? JSON.parse(init.body as string) : undefined }
      calls.push(call)
      const key = `${call.method} ${url}`
      if (!(key in answers)) return new Response(JSON.stringify({ title: `No fake for ${key}` }), { status: 404 })
      const raw = answers[key]
      const answer = typeof raw === 'function' ? (raw as (c: Call) => unknown)(call) : raw
      if (answer instanceof Problem) return new Response(JSON.stringify(answer.body), { status: answer.status })
      if (answer === undefined) return new Response(null, { status: 204 })
      return new Response(JSON.stringify(answer), { status: 200 })
    }),
  )
  return calls
}

export class Problem {
  constructor(
    readonly status: number,
    readonly body: object,
  ) {}
}

export const problem = (status: number, title: string, detail?: string) => new Problem(status, { title, detail })

/** Mounts a component inside a memory router, with PrimeVue unstyled, and waits for its first loads. */
export async function render(component: Component, props: Record<string, unknown> = {}, path = '/') {
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      { path: '/', component },
      { path: '/:rest(.*)*', component: { template: '<div />' } },
    ],
  })
  await router.push(path)
  const wrapper = mount(component, { props, attachTo: document.body, global: { plugins: [router, [PrimeVue, { unstyled: true }]] } })
  await flushPromises()
  return { wrapper, router }
}
