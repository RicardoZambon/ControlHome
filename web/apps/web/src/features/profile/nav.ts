import { UserRound } from '@lucide/vue'
import type { NavItem } from '../../lib/nav'

// The phones' tab bar is full with the home's own pages; the menu has the profile.
export const nav: NavItem[] = [
  {
    to: { name: 'profile' },
    icon: UserRound,
    labelKey: 'profile.nav',
    order: 20,
    group: 'settings',
    tabBar: false,
  },
]
