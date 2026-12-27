<script setup lang="ts">
import type { HomeMode } from '@controlhome/api-client'
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { MODES } from '../../../components/home/modes'
import ChoiceField from './ChoiceField.vue'

/** One of the home's modes; with `anyLabel` also "any" (`null`). */
const props = defineProps<{ modelValue: HomeMode | null; label: string; anyLabel?: string }>()
const emit = defineEmits<{ 'update:modelValue': [value: HomeMode | null] }>()
const { t } = useI18n()
const ANY = 'any'
const options = computed(() => [
  ...(props.anyLabel ? [{ value: ANY, label: props.anyLabel }] : []),
  ...MODES.map((value) => ({ value: value as string, label: t(`homeMode.${value}`) })),
])
</script>

<template>
  <ChoiceField
    :model-value="modelValue ?? ANY"
    :label="label"
    :options="options"
    @update:model-value="(value) => emit('update:modelValue', value === ANY ? null : (value as HomeMode))"
  />
</template>
