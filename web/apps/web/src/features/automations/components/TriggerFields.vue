<script setup lang="ts">
import type { AutomationTrigger } from '@controlhome/api-client'
import { Input, Label } from '@controlhome/ui'
import { computed, ref, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import { findSchema } from '../builder'
import { useAutomationContext } from '../context'
import AttributeFields from './AttributeFields.vue'
import ChoiceField from './ChoiceField.vue'
import DurationField from './DurationField.vue'
import ModeField from './ModeField.vue'
import NumberField from './NumberField.vue'
import PersonField from './PersonField.vue'
import ValueField from './ValueField.vue'
import WeekdayField from './WeekdayField.vue'

const props = defineProps<{ modelValue: AutomationTrigger }>()
const emit = defineEmits<{ 'update:modelValue': [value: AutomationTrigger] }>()
const { t } = useI18n()
const { home } = useAutomationContext()
const id = useId()

const set = (change: object) =>
  emit('update:modelValue', { ...props.modelValue, ...change } as AutomationTrigger)

const schema = computed(() =>
  props.modelValue.type === 'state' || props.modelValue.type === 'threshold'
    ? findSchema(home.facts.value, props.modelValue)
    : undefined,
)

/** Kept here: while the minutes are being typed (empty, 0) the offset has no sign. */
type SunSide = 'at' | 'before' | 'after'
const offset = props.modelValue.type === 'sun' ? (props.modelValue.offsetMinutes ?? 0) : 0
const sunSide = ref<SunSide>(offset === 0 ? 'at' : offset < 0 ? 'before' : 'after')
function setSunSide(side: SunSide): void {
  sunSide.value = side
  if (props.modelValue.type !== 'sun') return
  const minutes = Math.abs(props.modelValue.offsetMinutes ?? 0) || 30
  set({ offsetMinutes: side === 'at' ? 0 : side === 'before' ? -minutes : minutes })
}
function setSunMinutes(value: number | null): void {
  const minutes = Math.abs(value ?? Number.NaN)
  set({ offsetMinutes: sunSide.value === 'before' ? -minutes : minutes })
}
</script>

<template>
  <div class="grid gap-4 sm:grid-cols-2">
    <template v-if="modelValue.type === 'time'">
      <div class="grid content-start gap-2">
        <Label :for="id">{{ t('automations.fields.time') }}</Label>
        <Input
          :id="id"
          type="time"
          :model-value="modelValue.at"
          class="w-36 tabular-nums"
          @update:model-value="(value) => set({ at: String(value).slice(0, 5) })"
        />
      </div>
      <WeekdayField
        class="sm:col-span-2"
        :model-value="modelValue.weekdays"
        @update:model-value="(weekdays) => set({ weekdays })"
      />
    </template>

    <template v-else-if="modelValue.type === 'sun'">
      <ChoiceField
        :model-value="modelValue.event"
        :label="t('automations.fields.sunEvent')"
        :options="[
          { value: 'sunset', label: t('automations.sun.sunset') },
          { value: 'sunrise', label: t('automations.sun.sunrise') },
        ]"
        @update:model-value="(event) => set({ event })"
      />
      <div class="flex gap-3">
        <ChoiceField
          class="flex-1"
          :model-value="sunSide"
          :label="t('automations.fields.when')"
          :options="[
            { value: 'at', label: t('automations.sun.at') },
            { value: 'before', label: t('automations.sun.before') },
            { value: 'after', label: t('automations.sun.after') },
          ]"
          @update:model-value="setSunSide"
        />
        <NumberField
          v-if="sunSide !== 'at'"
          class="w-32"
          :label="t('automations.units.minutes')"
          :model-value="Math.abs(modelValue.offsetMinutes ?? 0)"
          @update:model-value="setSunMinutes"
        />
      </div>
      <WeekdayField
        class="sm:col-span-2"
        :model-value="modelValue.weekdays"
        @update:model-value="(weekdays) => set({ weekdays })"
      />
      <p v-if="!home.facts.value.hasLocation && home.home.value" class="text-sm sm:col-span-2">
        <RouterLink :to="{ name: 'settings-home' }" class="text-primary underline underline-offset-4">
          {{ t('automations.setLocation') }}
        </RouterLink>
      </p>
    </template>

    <template v-else-if="modelValue.type === 'state'">
      <AttributeFields
        :model-value="modelValue"
        accept="any"
        @update:model-value="
          (chosen) =>
            set({
              endpointId: chosen.endpointId,
              capabilityId: chosen.capabilityId,
              attribute: chosen.attribute,
              ...(modelValue.type === 'state' && chosen.attribute === modelValue.attribute
                ? {}
                : { from: null, to: null, forSeconds: 0 }),
            })
        "
      />
      <ValueField
        v-if="schema"
        :model-value="modelValue.to"
        :attribute="modelValue"
        :label="t('automations.fields.becomes')"
        :any-label="t('automations.fields.anyChange')"
        @update:model-value="(to) => set({ to })"
      />
      <DurationField
        v-if="schema && schema.type !== 'momentary'"
        :key="modelValue.attribute"
        :model-value="modelValue.forSeconds ?? 0"
        :label="t('automations.fields.for')"
        :help="t('automations.fields.forHelp')"
        @update:model-value="(forSeconds) => set({ forSeconds })"
      />
    </template>

    <template v-else-if="modelValue.type === 'presence'">
      <PersonField
        :model-value="modelValue.personId"
        :household-label="t(`automations.household.${modelValue.event}`)"
        @update:model-value="(personId) => set({ personId })"
      />
      <ChoiceField
        :model-value="modelValue.event"
        :label="t('automations.fields.movement')"
        :options="[
          { value: 'arrives', label: t('automations.presence.arrives') },
          { value: 'leaves', label: t('automations.presence.leaves') },
        ]"
        @update:model-value="(event) => set({ event })"
      />
    </template>

    <ModeField
      v-else-if="modelValue.type === 'mode'"
      :model-value="modelValue.to ?? null"
      :label="t('automations.fields.modeBecomes')"
      :any-label="t('automations.fields.anyChange')"
      @update:model-value="(to) => set({ to })"
    />

    <template v-else>
      <AttributeFields
        :model-value="modelValue"
        accept="numeric"
        @update:model-value="
          (chosen) =>
            set({
              endpointId: chosen.endpointId,
              capabilityId: chosen.capabilityId,
              attribute: chosen.attribute,
            })
        "
      />
      <template v-if="schema">
        <NumberField
          :model-value="modelValue.above"
          :label="t('automations.fields.above')"
          :unit="schema.type === 'number' ? schema.unit : null"
          @update:model-value="(above) => set({ above })"
        />
        <NumberField
          :model-value="modelValue.below"
          :label="t('automations.fields.below')"
          :unit="schema.type === 'number' ? schema.unit : null"
          @update:model-value="(below) => set({ below })"
        />
        <DurationField
          :model-value="modelValue.forSeconds ?? 0"
          :label="t('automations.fields.for')"
          :help="t('automations.fields.forHelp')"
          @update:model-value="(forSeconds) => set({ forSeconds })"
        />
      </template>
    </template>
  </div>
</template>
