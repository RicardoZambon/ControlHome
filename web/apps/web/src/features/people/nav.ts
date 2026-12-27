import { HeartHandshake } from '@lucide/vue'
import type { NavItem } from '../../lib/nav'

// Not in the phones' tab bar, which is full; the dashboard links here.
export const nav: NavItem[] = [
  {
    to: { name: 'people' },
    icon: HeartHandshake,
    labelKey: 'people.nav',
    order: 6,
    group: 'home',
    tabBar: false,
  },
]
