import { createRouter, createWebHistory, type RouteRecordRaw } from 'vue-router'
import { navigation } from './nav'
import { useAuth } from './auth/useAuth'

const comingSoon = navigation
  .filter((item) => item.arrives !== undefined)
  .map<RouteRecordRaw>((item) => ({
    path: item.to,
    component: () => import('./views/ComingSoonView.vue'),
    props: { item },
    meta: { roles: item.roles },
  }))

export const routes: RouteRecordRaw[] = [
  { path: '/signin', component: () => import('./views/SignInView.vue'), meta: { public: true } },
  { path: '/auth/callback', component: () => import('./views/CallbackView.vue'), meta: { public: true } },
  {
    path: '/',
    component: () => import('./layouts/AppShell.vue'),
    children: [
      { path: '', component: () => import('./views/OverviewView.vue') },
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
  const roles = to.meta.roles as string[] | undefined
  if (roles && !roles.some((role) => profile.roles.includes(role as never))) return { path: '/' }
  return true
})
