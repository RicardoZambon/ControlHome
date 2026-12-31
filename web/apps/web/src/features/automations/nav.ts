import { Workflow } from '@lucide/vue'
import type { NavItem } from '../../lib/nav'

// Everyone sees what the home does by itself; only Admins change it.
export const nav: NavItem[] = [
  { to: { name: 'automations' }, icon: Workflow, labelKey: 'automations.nav', order: 4, group: 'home' },
]
