<script setup lang="ts">
import { Input, Label } from '@controlhome/ui'
import { ref, useId, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { parseDecimal } from '../../../lib/validation'

/** An optional number (empty is `null`). */
const props = defineProps<{ modelValue: number | null | undefined; label: string; unit?: string | null }>()
const emit = defineEmits<{ 'update:modelValue': [value: number | null] }>()
const { locale } = useI18n()
const id = useId()

const text = ref('')
watch(
  () => props.modelValue,
  (value) => {
    if (value == null) text.value = ''
    else if (Number.isFinite(value) && parseDecimal(text.value, locale.value) !== value)
      text.value = new Intl.NumberFormat(locale.value, {
        maximumFractionDigits: 6,
        useGrouping: false,
      }).format(value)
  },
  { immediate: true },
)

function update(value: string | number): void {
  text.value = String(value)
  emit('update:modelValue', parseDecimal(text.value, locale.value))
}
</script>

<template>
  <div class="grid content-start gap-2">
    <Label :for="id">{{ label }}</Label>
    <div class="flex items-center gap-2">
      <Input
        :id="id"
        :model-value="text"
        inputmode="decimal"
        autocomplete="off"
        class="tabular-nums"
        @update:model-value="update"
      />
      <span v-if="unit" class="shrink-0 text-sm text-muted-foreground">{{ unit }}</span>
    </div>
  </div>
</template>
