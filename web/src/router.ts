import { createRouter, createWebHistory, type RouteRecordRaw } from 'vue-router'
import { navigation } from './nav'
import { useAuth } from './auth/useAuth'
import type { Permission } from './api/types'

const comingSoon = navigation
  .filter((item) => item.arrives !== undefined)
  .map<RouteRecordRaw>((item) => ({
    path: item.to,
    component: () => import('./views/ComingSoonView.vue'),
    props: { item },
    meta: { needs: item.needs },
  }))

export const routes: RouteRecordRaw[] = [
  { path: '/signin', component: () => import('./views/SignInView.vue'), meta: { public: true } },
  { path: '/auth/callback', component: () => import('./views/CallbackView.vue'), meta: { public: true } },
  {
    path: '/',
    component: () => import('./layouts/AppShell.vue'),
    children: [
      { path: '', component: () => import('./views/OverviewView.vue') },
      { path: 'packages', component: () => import('./views/PackagesView.vue') },
      { path: 'requests', component: () => import('./views/RequestsView.vue'), meta: { needs: 'flock.request' } },
      { path: 'requests/:id', component: () => import('./views/RequestDetailView.vue'), props: true },
      { path: 'review', component: () => import('./views/ReviewView.vue'), meta: { needs: 'flock.review' } },
      { path: 'advisories', component: () => import('./views/AdvisoriesView.vue') },
      { path: 'tokens', component: () => import('./views/TokensView.vue') },
      ...comingSoon,
      { path: ':rest(.*)*', component: () => import('./views/NotFoundView.vue') },
    ],
  },
]

export const router = createRouter({ history: createWebHistory(), routes })

router.beforeEach(async (to) => {
  if (to.meta.public) return true
  const auth = useAuth()
  const profile = auth.profile.value ?? (await auth.refresh())
  if (!profile) return { path: '/signin', query: { returnTo: to.fullPath } }
  const needs = to.meta.needs as Permission | undefined
  if (needs && !profile.permissions.includes(needs)) return { path: '/' }
  return true
})
