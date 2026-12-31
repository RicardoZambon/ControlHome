<script setup lang="ts">
import type { AutomationCondition } from '@controlhome/api-client'
import { Input, Label, Switch } from '@controlhome/ui'
import { computed, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import { findSchema, isLocked, type ConditionDraft } from '../builder'
import { useAutomationContext } from '../context'
import AttributeFields from './AttributeFields.vue'
import ChoiceField from './ChoiceField.vue'
import ModeField from './ModeField.vue'
import NumberField from './NumberField.vue'
import PersonField from './PersonField.vue'
import ValueField from './ValueField.vue'
import WeekdayField from './WeekdayField.vue'

const props = defineProps<{ modelValue: ConditionDraft }>()
const emit = defineEmits<{ 'update:modelValue': [value: ConditionDraft] }>()
const { t } = useI18n()
const { home, describe } = useAutomationContext()
const id = useId()

const condition = computed(() => props.modelValue.condition)
const set = (change: object) =>
  emit('update:modelValue', {
    ...props.modelValue,
    condition: { ...condition.value, ...change } as AutomationCondition,
  })
const unit = computed(() => {
  if (condition.value.type !== 'threshold') return null
  const schema = findSchema(home.facts.value, condition.value)
  return schema?.type === 'number' ? schema.unit : null
})
</script>

<template>
  <div v-if="isLocked(condition)" class="grid gap-2 text-sm">
    <p>{{ describe.condition(condition) }}</p>
    <p class="text-muted-foreground">{{ t('automations.lockedCondition') }}</p>
  </div>
  <div v-else class="grid gap-4 sm:grid-cols-2">
    <template v-if="condition.type === 'state'">
      <AttributeFields
        :model-value="condition"
        accept="state"
        @update:model-value="
          (ref) =>
            set({
              endpointId: ref.endpointId,
              capabilityId: ref.capabilityId,
              attribute: ref.attribute,
              ...(condition.type === 'state' && ref.attribute === condition.attribute
                ? {}
                : { is: { kind: 'null' } }),
            })
        "
      />
      <ValueField
        :model-value="condition.is"
        :attribute="condition"
        :label="t('automations.fields.is')"
        @update:model-value="(is) => set({ is: is ?? { kind: 'null' } })"
      />
    </template>
    <template v-else-if="condition.type === 'threshold'">
      <AttributeFields
        :model-value="condition"
        accept="numeric"
        @update:model-value="
          (ref) =>
            set({ endpointId: ref.endpointId, capabilityId: ref.capabilityId, attribute: ref.attribute })
        "
      />
      <NumberField
        :model-value="condition.above"
        :label="t('automations.fields.above')"
        :unit="unit"
        @update:model-value="(above) => set({ above })"
      />
      <NumberField
        :model-value="condition.below"
        :label="t('automations.fields.below')"
        :unit="unit"
        @update:model-value="(below) => set({ below })"
      />
    </template>
    <template v-else-if="condition.type === 'time'">
      <div v-for="side in ['after', 'before'] as const" :key="side" class="grid content-start gap-2">
        <Label :for="`${id}-${side}`">{{ t(`automations.fields.${side}`) }}</Label>
        <Input
          :id="`${id}-${side}`"
          type="time"
          :model-value="condition[side] ?? ''"
          class="w-36 tabular-nums"
          @update:model-value="(value) => set({ [side]: String(value).slice(0, 5) || null })"
        />
      </div>
      <WeekdayField
        class="sm:col-span-2"
        :model-value="condition.weekdays"
        @update:model-value="(weekdays) => set({ weekdays })"
      />
    </template>
    <template v-else-if="condition.type === 'presence'">
      <PersonField
        :model-value="condition.personId"
        :household-label="t(`automations.household.${condition.is === 'away' ? 'away' : 'home'}`)"
        @update:model-value="(personId) => set({ personId })"
      />
      <ChoiceField
        :model-value="condition.is"
        :label="t('automations.fields.is')"
        :options="[
          { value: 'home', label: t('automations.presence.home') },
          { value: 'away', label: t('automations.presence.away') },
        ]"
        @update:model-value="(is) => set({ is })"
      />
    </template>
    <ModeField
      v-else-if="condition.type === 'mode'"
      :model-value="condition.is"
      :label="t('automations.fields.homeMode')"
      @update:model-value="(is) => is && set({ is })"
    />
    <div class="flex items-center gap-3 sm:col-span-2">
      <Switch
        :id="`${id}-not`"
        :model-value="modelValue.negate"
        @update:model-value="(negate: boolean) => emit('update:modelValue', { ...modelValue, negate })"
      />
      <Label :for="`${id}-not`" class="font-normal">{{ t('automations.fields.negate') }}</Label>
    </div>
  </div>
</template>
