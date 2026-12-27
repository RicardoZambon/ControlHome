<script setup lang="ts">
import { setHomeMode, type HomeMode } from '@controlhome/api-client'
import { ToggleGroup, ToggleGroupItem } from '@controlhome/ui'
import { computed, ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { useProblem } from '../../composables/useProblem'
import { unwrap } from '../../lib/problem'
import { useHomeStore } from '../../stores/home'
import { useSessionStore } from '../../stores/session'
import { MODES, MODE_ICONS } from './modes'

/** The home's mode. Admins and Members change it; a Viewer reads it. */
const { t } = useI18n()
const homes = useHomeStore()
const session = useSessionStore()
const problem = useProblem()

const mode = computed(() => homes.home?.mode)
const canSet = computed(() => session.hasRole('Admin', 'Member'))
const saving = ref(false)

async function choose(value: unknown): Promise<void> {
  // Pressing the chosen one again clears a toggle group; a home always has a mode.
  if (typeof value !== 'string' || value === mode.value) return
  saving.value = true
  try {
    homes.home = unwrap(await setHomeMode({ body: { mode: value as HomeMode } }))
  } catch (error) {
    problem.toastError(error)
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <ToggleGroup
    v-if="mode && canSet"
    type="single"
    variant="outline"
    :model-value="mode"
    :disabled="saving"
    :aria-label="t('homeMode.label')"
    class="max-w-full max-sm:w-full"
    data-slot="mode-picker"
    @update:model-value="choose"
  >
    <ToggleGroupItem v-for="value in MODES" :key="value" :value="value" class="max-sm:flex-1 max-sm:px-1.5">
      <component :is="MODE_ICONS[value]" aria-hidden="true" class="max-sm:hidden" />
      {{ t(`homeMode.${value}`) }}
    </ToggleGroupItem>
  </ToggleGroup>
  <p v-else-if="mode" class="flex items-center gap-2 text-sm" data-slot="mode">
    <component :is="MODE_ICONS[mode]" class="size-4 text-muted-foreground" aria-hidden="true" />
    <span class="text-muted-foreground">{{ t('homeMode.label') }}:</span>
    {{ t(`homeMode.${mode}`) }}
  </p>
</template>
