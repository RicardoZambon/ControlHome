<script setup lang="ts" generic="T extends string">
import { Label, Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from '@controlhome/ui'
import { useId } from 'vue'

/** A labelled select for a short list. */
defineProps<{
  modelValue: T | undefined
  label: string
  options: readonly { value: T; label: string }[]
  placeholder?: string
  disabled?: boolean
}>()
const emit = defineEmits<{ 'update:modelValue': [value: T] }>()
const id = useId()
</script>

<template>
  <div class="grid content-start gap-2">
    <Label :for="id">{{ label }}</Label>
    <Select
      :model-value="modelValue"
      :disabled="disabled"
      @update:model-value="(value) => emit('update:modelValue', value as T)"
    >
      <SelectTrigger :id="id" class="w-full min-w-0">
        <SelectValue :placeholder="placeholder" />
      </SelectTrigger>
      <SelectContent>
        <SelectItem v-for="option in options" :key="option.value" :value="option.value">
          {{ option.label }}
        </SelectItem>
      </SelectContent>
    </Select>
  </div>
</template>
