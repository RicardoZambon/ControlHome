import type { HomeMode } from '@controlhome/api-client'
import { House, LogOut, Moon, Plane } from '@lucide/vue'
import type { Component } from 'vue'

export const MODES = ['home', 'away', 'night', 'vacation'] as const satisfies readonly HomeMode[]
export const MODE_ICONS: Record<HomeMode, Component> = {
  home: House,
  away: LogOut,
  night: Moon,
  vacation: Plane,
}
