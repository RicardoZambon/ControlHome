<script setup lang="ts">
import type { Weekday } from '@controlhome/api-client'
import { Toggle } from '@controlhome/ui'
import { useId } from 'vue'
import { useI18n } from 'vue-i18n'
import { WEEKDAYS } from '../builder'
import { weekdayName } from '../describe'

/** The days something counts on; none chosen means every day. */
const props = defineProps<{ modelValue: readonly Weekday[] | null | undefined }>()
const emit = defineEmits<{ 'update:modelValue': [value: Weekday[] | null] }>()
const { t, locale } = useI18n()
const id = useId()

function toggle(day: Weekday, on: boolean): void {
  const next = WEEKDAYS.filter((entry) => (entry === day ? on : props.modelValue?.includes(entry)))
  emit('update:modelValue', next.length > 0 ? next : null)
}
</script>

<template>
  <div role="group" :aria-labelledby="id" class="grid gap-2">
    <p :id="id" class="text-sm leading-none font-medium">
      {{ t('automations.fields.weekdays') }}
      <span v-if="!modelValue?.length" class="font-normal text-muted-foreground">
        · {{ t('automations.fields.everyDay') }}
      </span>
    </p>
    <div class="flex flex-wrap gap-1.5">
      <Toggle
        v-for="day in WEEKDAYS"
        :key="day"
        variant="outline"
        size="sm"
        class="min-w-12"
        :aria-label="weekdayName(day, locale, 'long')"
        :model-value="modelValue?.includes(day) ?? false"
        @update:model-value="(on: boolean) => toggle(day, on)"
      >
        {{ weekdayName(day, locale, 'short') }}
      </Toggle>
    </div>
  </div>
</template>
