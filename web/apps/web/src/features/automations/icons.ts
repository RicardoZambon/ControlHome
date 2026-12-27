import { Bell, Clapperboard, Clock, Gauge, Layers2, Sunset, Timer, ToggleRight, Zap } from '@lucide/vue'
import type { Component } from 'vue'
import type { ActionType, TriggerType } from './builder'

export const TRIGGER_ICONS: Record<TriggerType, Component> = {
  sun: Sunset,
  time: Clock,
  state: ToggleRight,
  threshold: Gauge,
}
export const CONDITION_ICONS: Record<string, Component> = {
  state: ToggleRight,
  threshold: Gauge,
  time: Clock,
  all: Layers2,
  any: Layers2,
  not: Layers2,
}
export const ACTION_ICONS: Record<ActionType, Component> = {
  command: Zap,
  scene: Clapperboard,
  delay: Timer,
  notify: Bell,
}
