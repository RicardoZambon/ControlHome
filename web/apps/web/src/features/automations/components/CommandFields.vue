<script setup lang="ts">
import type { SceneCommand } from '@controlhome/api-client'
import { Label } from '@controlhome/ui'
import { ShieldAlert } from '@lucide/vue'
import { computed, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import SearchableSelect from '../../../components/SearchableSelect.vue'
import { attributeLabel, commandLabel, valueLabel } from '../../../components/devices/format'
import SchemaField from '../../../components/schema/SchemaField.vue'
import { defaultValueFor } from '../../../components/schema/schema'
import { useDevicesStore } from '../../../stores/devices'
import { argumentFields, isCritical } from '../builder'
import { useAutomationContext } from '../context'
import ChoiceField from './ChoiceField.vue'

/** A device, one of its commands and the command's values. */
const props = defineProps<{ modelValue: SceneCommand }>()
const emit = defineEmits<{ 'update:modelValue': [value: SceneCommand] }>()
const { t, te } = useI18n()
const { home } = useAutomationContext()
const devices = useDevicesStore()
const id = useId()

function commandsOf(endpointId: string) {
  return (home.facts.value.endpoints.get(endpointId)?.endpoint.capabilities ?? [])
    .filter((capability) => !capability.retired)
    .flatMap((capability) =>
      (devices.definitionOf(capability)?.commands ?? [])
        // A picture taken by nobody helps nobody, and free JSON has no field.
        .filter(
          (command) =>
            capability.capabilityId !== 'camera' &&
            !command.arguments.some((argument) => argument.required && argument.schema.type === 'json'),
        )
        .map((command) => ({ capabilityId: capability.capabilityId, command: command.name })),
    )
}
const keyOf = (entry: { capabilityId: string; command: string }) => `${entry.capabilityId}|${entry.command}`

const endpoints = computed(() =>
  [...home.facts.value.endpoints.keys()]
    .filter((endpointId) => commandsOf(endpointId).length > 0)
    .map((endpointId) => {
      const roomId = home.facts.value.endpoints.get(endpointId)?.endpoint.effectiveRoomId
      return {
        value: endpointId,
        label: home.nameOf(endpointId) ?? '',
        hint: roomId == null ? undefined : devices.roomsById.get(roomId)?.name,
      }
    }),
)
const commands = computed(() =>
  commandsOf(props.modelValue.endpointId).map((entry) => ({
    value: keyOf(entry),
    label: commandLabel(entry.command, t, te),
  })),
)
const fields = computed(() =>
  argumentFields(home.facts.value, props.modelValue, (key) =>
    attributeLabel(key, t, te, props.modelValue.capabilityId),
  ),
)
const values = computed(() => (props.modelValue.arguments ?? {}) as Record<string, unknown>)

function choose(endpointId: string, entry: { capabilityId: string; command: string } | undefined): void {
  const next = { endpointId, capabilityId: entry?.capabilityId ?? '', command: entry?.command ?? '' }
  const args = Object.fromEntries(
    argumentFields(home.facts.value, next)
      .filter((field) => field.required)
      .map((field) => [field.key, defaultValueFor(field.schema, field.constraint)]),
  )
  emit('update:modelValue', {
    ...props.modelValue,
    ...next,
    arguments: Object.keys(args).length > 0 ? args : null,
  })
}
function chooseEndpoint(endpointId: string): void {
  if (endpointId === props.modelValue.endpointId) return
  const options = commandsOf(endpointId)
  choose(endpointId, options.find((entry) => keyOf(entry) === keyOf(props.modelValue)) ?? options[0])
}
function chooseCommand(key: string): void {
  choose(
    props.modelValue.endpointId,
    commandsOf(props.modelValue.endpointId).find((entry) => keyOf(entry) === key),
  )
}
function setArgument(key: string, value: unknown): void {
  const next = { ...values.value, [key]: value }
  // An empty optional value is left out.
  if (value === undefined || value === '') delete next[key]
  emit('update:modelValue', { ...props.modelValue, arguments: Object.keys(next).length > 0 ? next : null })
}
</script>

<template>
  <div class="grid gap-4 sm:grid-cols-2">
    <div class="grid content-start gap-2">
      <Label :for="id">{{ t('automations.fields.device') }}</Label>
      <SearchableSelect
        :id="id"
        :model-value="modelValue.endpointId"
        :options="endpoints"
        :label="t('automations.fields.device')"
        :placeholder="t('automations.fields.chooseDevice')"
        :search-placeholder="t('automations.fields.searchDevice')"
        :empty-text="t('common.noResults')"
        @update:model-value="chooseEndpoint"
      />
    </div>
    <ChoiceField
      :model-value="modelValue.command ? keyOf(modelValue) : undefined"
      :label="t('automations.fields.command')"
      :options="commands"
      :placeholder="t('schema.choose')"
      :disabled="commands.length === 0"
      @update:model-value="chooseCommand"
    />
    <SchemaField
      v-for="field in fields"
      :key="`${keyOf(modelValue)}|${field.key}`"
      :schema="field.schema"
      :constraint="field.constraint"
      :required="field.required"
      :label="field.required ? field.label : `${field.label} (${t('common.optional').toLowerCase()})`"
      :option-label="(value) => valueLabel(field.key, value, t, te)"
      :model-value="values[field.key]"
      @update:model-value="(value) => setArgument(field.key, value)"
    />
    <p
      v-if="isCritical(home.facts.value, modelValue)"
      class="flex items-center gap-2 text-sm text-muted-foreground sm:col-span-2"
    >
      <ShieldAlert class="size-4 shrink-0 text-state-warn" />
      {{ t('automations.safety.command') }}
    </p>
  </div>
</template>
