<script setup lang="ts">
import type { AttributeDefinitionDto } from '@controlhome/api-client'
import { Label } from '@controlhome/ui'
import { computed, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import SearchableSelect from '../../../components/SearchableSelect.vue'
import { capabilityLabel } from '../../../components/devices/format'
import { useDevicesStore } from '../../../stores/devices'
import { useAutomationContext } from '../context'
import ChoiceField from './ChoiceField.vue'

/** A device and one of its values. `numeric`: only numbers; `state`: only lasting values (no button presses). */
type Ref = { endpointId: string; capabilityId: string; attribute: string }
const props = defineProps<{ modelValue: Ref; accept: 'any' | 'state' | 'numeric' }>()
const emit = defineEmits<{ 'update:modelValue': [value: Ref] }>()
const { t, te } = useI18n()
const { home, describe } = useAutomationContext()
const devices = useDevicesStore()
const id = useId()

function fits(definition: AttributeDefinitionDto): boolean {
  const type = definition.schema.type
  if (props.accept === 'numeric') return type === 'number'
  if (type === 'json' || type === 'flags') return false
  return props.accept === 'any' || type !== 'momentary'
}

function attributesOf(endpointId: string): { ref: Ref; label: string }[] {
  const entry = home.facts.value.endpoints.get(endpointId)
  return (entry?.endpoint.capabilities ?? [])
    .filter((capability) => !capability.retired)
    .flatMap((capability) => {
      // A device reports only some of the values its capability knows.
      const reported = new Set(capability.attributes.map((attribute) => attribute.key))
      return (devices.definitionOf(capability)?.attributes ?? [])
        .filter((definition) => fits(definition) && (reported.size === 0 || reported.has(definition.key)))
        .map((definition) => {
          const ref = { endpointId, capabilityId: capability.capabilityId, attribute: definition.key }
          const label = describe.attribute(ref)
          const group = capabilityLabel(capability.capabilityId, t, te, entry?.device.deviceClass)
          return { ref, label: label === group ? label : `${group} · ${label}` }
        })
    })
}

const endpoints = computed(() =>
  [...home.facts.value.endpoints.keys()]
    // What belongs to a person shows no values: automations use the person.
    .filter(
      (endpointId) =>
        !home.facts.value.endpoints.get(endpointId)?.device.belongsToPerson &&
        attributesOf(endpointId).length > 0,
    )
    .map((endpointId) => {
      const roomId = home.facts.value.endpoints.get(endpointId)?.endpoint.effectiveRoomId
      return {
        value: endpointId,
        label: home.nameOf(endpointId) ?? '',
        hint: roomId == null ? undefined : devices.roomsById.get(roomId)?.name,
      }
    }),
)
const keyOf = (ref: Ref) => `${ref.capabilityId}|${ref.attribute}`
const attributes = computed(() =>
  attributesOf(props.modelValue.endpointId).map((entry) => ({ value: keyOf(entry.ref), label: entry.label })),
)

function chooseEndpoint(endpointId: string): void {
  if (endpointId === props.modelValue.endpointId) return
  const options = attributesOf(endpointId)
  // The same value of another device, else its first one.
  const same = options.find((entry) => keyOf(entry.ref) === keyOf(props.modelValue))
  emit('update:modelValue', (same ?? options[0])!.ref)
}
function chooseAttribute(key: string): void {
  const chosen = attributesOf(props.modelValue.endpointId).find((entry) => keyOf(entry.ref) === key)
  if (chosen) emit('update:modelValue', chosen.ref)
}
</script>

<template>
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
    :model-value="modelValue.attribute ? keyOf(modelValue) : undefined"
    :label="t('automations.fields.attribute')"
    :options="attributes"
    :placeholder="t('schema.choose')"
    :disabled="attributes.length === 0"
    @update:model-value="chooseAttribute"
  />
</template>
