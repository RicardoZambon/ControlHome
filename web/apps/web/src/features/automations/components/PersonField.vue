<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useAutomationContext } from '../context'
import ChoiceField from './ChoiceField.vue'

/** A person who shares where they are, or the household (`null`). */
const props = defineProps<{ modelValue: string | null | undefined; householdLabel: string }>()
const emit = defineEmits<{ 'update:modelValue': [value: string | null] }>()
const { t } = useI18n()
const { home } = useAutomationContext()
const HOUSEHOLD = 'household'
const options = computed(() => [
  { value: HOUSEHOLD, label: props.householdLabel },
  ...home.people.value
    // The chosen one stays in the list when they stop sharing; the entry says what is wrong.
    .filter((person) => person.shared || person.id === props.modelValue)
    .map((person) => ({ value: person.id, label: person.name })),
])
</script>

<template>
  <div class="grid content-start gap-2">
    <ChoiceField
      :model-value="modelValue ?? HOUSEHOLD"
      :label="t('automations.fields.person')"
      :options="options"
      :placeholder="t('automations.text.removedPerson')"
      @update:model-value="(value) => emit('update:modelValue', value === HOUSEHOLD ? null : value)"
    />
    <p class="text-sm text-muted-foreground">{{ t('automations.personHelp') }}</p>
  </div>
</template>
