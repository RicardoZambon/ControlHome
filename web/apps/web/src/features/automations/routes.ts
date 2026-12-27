import type { RouteRecordRaw } from 'vue-router'

export const routes: RouteRecordRaw[] = [
  {
    path: '/automations',
    name: 'automations',
    component: () => import('./pages/AutomationsPage.vue'),
    meta: { titleKey: 'automations.title' },
  },
  {
    path: '/automations/new',
    name: 'automation-new',
    component: () => import('./pages/AutomationPage.vue'),
    meta: { roles: ['Admin'], titleKey: 'automations.new' },
  },
  {
    path: '/automations/:id',
    name: 'automation',
    component: () => import('./pages/AutomationPage.vue'),
    meta: { titleKey: 'automations.one' },
  },
  {
    path: '/scenes/new',
    name: 'scene-new',
    component: () => import('./pages/ScenePage.vue'),
    meta: { roles: ['Admin'], titleKey: 'automations.scenes.new' },
  },
  {
    path: '/scenes/:id',
    name: 'scene',
    component: () => import('./pages/ScenePage.vue'),
    meta: { roles: ['Admin'], titleKey: 'automations.scenes.one' },
  },
]
