<script setup lang="ts">
import { Button } from '@controlhome/ui'
import { ArrowDown, ArrowUp, X } from '@lucide/vue'
import type { Component } from 'vue'
import { useI18n } from 'vue-i18n'
import { useAutomationContext } from '../context'

/** One trigger, condition or action: what it is, its fields, its problems, and buttons to move or remove it. */
defineProps<{
  title: string
  icon: Component
  /** Error codes. */
  errors?: readonly string[]
  position?: number
  count?: number
  movable?: boolean
}>()
const emit = defineEmits<{ move: [by: -1 | 1]; remove: [] }>()
const { t } = useI18n()
const { describe } = useAutomationContext()
</script>

<template>
  <li class="grid gap-4 rounded-xl border bg-card p-4 shadow-xs sm:p-5" data-slot="entry">
    <div class="flex items-center gap-3">
      <component :is="icon" class="size-4 shrink-0 text-muted-foreground" aria-hidden="true" />
      <h3 class="min-w-0 flex-1 truncate text-sm font-medium">{{ title }}</h3>
      <div class="-my-1 -mr-2 flex">
        <template v-if="movable && (count ?? 0) > 1">
          <Button
            type="button"
            variant="ghost"
            size="icon-sm"
            :disabled="position === 0"
            :aria-label="t('automations.actions.moveUp', { what: title })"
            @click="emit('move', -1)"
          >
            <ArrowUp />
          </Button>
          <Button
            type="button"
            variant="ghost"
            size="icon-sm"
            :disabled="position === (count ?? 0) - 1"
            :aria-label="t('automations.actions.moveDown', { what: title })"
            @click="emit('move', 1)"
          >
            <ArrowDown />
          </Button>
        </template>
        <Button
          type="button"
          variant="ghost"
          size="icon-sm"
          :aria-label="t('automations.actions.remove', { what: title })"
          @click="emit('remove')"
        >
          <X />
        </Button>
      </div>
    </div>
    <slot />
    <p v-for="code in errors" :key="code" class="text-sm text-destructive" role="alert">
      {{ describe.error(code) }}
    </p>
  </li>
</template>
