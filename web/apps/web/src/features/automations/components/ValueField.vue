<script setup lang="ts">
import type { StateValue } from '@controlhome/api-client'
import { Input, Label } from '@controlhome/ui'
import { computed, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import { allowedValues, constraintFor } from '../../../components/schema/schema'
import { boolState, numberState, sameState, stringState } from '../../../lib/stateValue'
import { findCapability, findSchema } from '../builder'
import { useAutomationContext } from '../context'
import ChoiceField from './ChoiceField.vue'
import NumberField from './NumberField.vue'

/** A value an attribute can have. With `anyLabel` it is optional (`null` is any value). */
const props = defineProps<{
  modelValue: StateValue | null | undefined
  attribute: { endpointId: string; capabilityId: string; attribute: string }
  label: string
  anyLabel?: string
}>()
const emit = defineEmits<{ 'update:modelValue': [value: StateValue | null] }>()
const { t } = useI18n()
const { home, describe } = useAutomationContext()
const id = useId()

const schema = computed(() => findSchema(home.facts.value, props.attribute))
const ANY = 'any'

const choices = computed<{ key: string; state: StateValue }[] | undefined>(() => {
  switch (schema.value?.type) {
    case 'bool':
      return [true, false].map((value) => ({ key: `b:${value}`, state: boolState(value) }))
    case 'enum':
    case 'momentary': {
      const constraints = findCapability(
        home.facts.value,
        props.attribute.endpointId,
        props.attribute.capabilityId,
      )?.constraints
      return allowedValues(schema.value, constraintFor(constraints, props.attribute.attribute)).map(
        (value) => ({ key: `s:${value}`, state: stringState(value) }),
      )
    }
    default:
      return undefined
  }
})
const options = computed(() => [
  ...(props.anyLabel ? [{ value: ANY, label: props.anyLabel }] : []),
  ...(choices.value ?? []).map((choice) => ({
    value: choice.key,
    label: describe.value(props.attribute, choice.state),
  })),
])
const isEmpty = computed(() => !props.modelValue || props.modelValue.kind === 'null')
const chosen = computed(() =>
  isEmpty.value
    ? props.anyLabel
      ? ANY
      : undefined
    : choices.value?.find((choice) => sameState(choice.state, props.modelValue))?.key,
)
</script>

<template>
  <ChoiceField
    v-if="choices"
    :model-value="chosen"
    :label="label"
    :options="options"
    :placeholder="t('schema.choose')"
    @update:model-value="
      (key) => emit('update:modelValue', choices?.find((choice) => choice.key === key)?.state ?? null)
    "
  />
  <NumberField
    v-else-if="schema?.type === 'number'"
    :model-value="modelValue?.n"
    :label="anyLabel ? `${label} (${t('common.optional').toLowerCase()})` : label"
    :unit="schema.unit"
    @update:model-value="(value) => emit('update:modelValue', value === null ? null : numberState(value))"
  />
  <div v-else-if="schema?.type === 'string'" class="grid content-start gap-2">
    <Label :for="id">
      {{ anyLabel ? `${label} (${t('common.optional').toLowerCase()})` : label }}
    </Label>
    <Input
      :id="id"
      :model-value="modelValue?.s ?? ''"
      autocomplete="off"
      @update:model-value="
        (value) => emit('update:modelValue', String(value) ? stringState(String(value)) : null)
      "
    />
  </div>
</template>
