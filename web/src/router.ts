import { createRouter, createWebHistory, type RouteRecordRaw } from 'vue-router'
import { navigation } from './nav'
import { useAuth } from './auth/useAuth'
import { routeAccess, type AccessMeta } from './access'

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
      { path: 'packages', component: () => import('./views/PackagesView.vue'), meta: { needs: 'flock.read' } },
      { path: 'requests', component: () => import('./views/RequestsView.vue'), meta: { needs: 'flock.request' } },
      { path: 'requests/:id', component: () => import('./views/RequestDetailView.vue'), props: true, meta: { needs: 'flock.read' } },
      { path: 'review', component: () => import('./views/ReviewView.vue'), meta: { needs: 'flock.review' } },
      { path: 'advisories', component: () => import('./views/AdvisoriesView.vue'), meta: { needs: 'flock.read' } },
      { path: 'insights', component: () => import('./views/InsightsView.vue'), meta: { needs: 'flock.read' } },
      { path: 'groups', component: () => import('./views/GroupsView.vue'), meta: { needs: 'flock.read' } },
      { path: 'evidence', component: () => import('./views/EvidenceView.vue'), meta: { needs: 'flock.evidence' } },
      { path: 'evidence/report', component: () => import('./views/EvidenceReportView.vue'), meta: { needs: 'flock.evidence' } },
      { path: 'audit', component: () => import('./views/AuditView.vue'), meta: { needs: 'flock.audit' } },
      { path: 'tokens', component: () => import('./views/TokensView.vue'), meta: { needs: 'flock.read' } },
      { path: 'settings', component: () => import('./views/SettingsView.vue'), meta: { needs: 'flock.administer' } },
      { path: 'vault', component: () => import('./views/VaultView.vue'), meta: { needs: 'flock.manage-secrets' } },
      { path: 'notifications', component: () => import('./views/NotificationsView.vue'), meta: { needs: 'flock.read' } },
      { path: 'denied', component: () => import('./views/DeniedView.vue') },
      ...comingSoon,
      { path: ':rest(.*)*', component: () => import('./views/NotFoundView.vue') },
    ],
  },
]

export const router = createRouter({ history: createWebHistory(), routes })

router.beforeEach(async (to) => {
  const meta = to.meta as AccessMeta
  if (meta.public) return true
  const auth = useAuth()
  return routeAccess(meta, to.fullPath, auth.profile.value ?? (await auth.refresh()))
})
