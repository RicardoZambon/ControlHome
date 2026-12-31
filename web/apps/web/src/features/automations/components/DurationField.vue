<script setup lang="ts">
import { Input, Label, Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@controlhome/ui'
import { ref, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import { parseDecimal } from '../../../lib/validation'

/** A length of time in seconds, typed as a number of seconds, minutes or hours. */
const props = defineProps<{ modelValue: number; label: string; help?: string }>()
const emit = defineEmits<{ 'update:modelValue': [value: number] }>()
const { t, locale } = useI18n()
const id = useId()

const UNITS = { seconds: 1, minutes: 60, hours: 3600 } as const
type Unit = keyof typeof UNITS

const unit = ref<Unit>(
  props.modelValue > 0 && props.modelValue % 3600 === 0
    ? 'hours'
    : props.modelValue % 60 === 0
      ? 'minutes'
      : 'seconds',
)
const text = ref(String(props.modelValue / UNITS[unit.value]))

function update(): void {
  const amount = parseDecimal(text.value, locale.value) ?? 0
  // Not a number stays one, so the check before saving finds it.
  emit('update:modelValue', Math.round(amount * UNITS[unit.value]))
}
function setUnit(value: unknown): void {
  unit.value = value as Unit
  update()
}
function setText(value: string | number): void {
  text.value = String(value)
  update()
}
</script>

<template>
  <div class="grid content-start gap-2">
    <Label :for="id">{{ label }}</Label>
    <div class="flex gap-2">
      <Input
        :id="id"
        :model-value="text"
        inputmode="decimal"
        autocomplete="off"
        class="w-24 tabular-nums"
        :aria-describedby="help ? `${id}-help` : undefined"
        @update:model-value="setText"
      />
      <Select :model-value="unit" @update:model-value="setUnit">
        <SelectTrigger class="min-w-32" :aria-label="t('automations.fields.unit')">
          <SelectValue />
        </SelectTrigger>
        <SelectContent>
          <SelectItem v-for="(_, name) in UNITS" :key="name" :value="name">
            {{ t(`automations.units.${name}`) }}
          </SelectItem>
        </SelectContent>
      </Select>
    </div>
    <p v-if="help" :id="`${id}-help`" class="text-sm text-muted-foreground">{{ help }}</p>
  </div>
</template>
