<script setup lang="ts">
import type { AutomationAction } from '@controlhome/api-client'
import { Label, Switch, Textarea } from '@controlhome/ui'
import { computed, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import { MESSAGE_MAX } from '../builder'
import { useAutomationContext } from '../context'
import ChoiceField from './ChoiceField.vue'
import CommandFields from './CommandFields.vue'
import DurationField from './DurationField.vue'
import ModeField from './ModeField.vue'

const props = defineProps<{ modelValue: AutomationAction }>()
const emit = defineEmits<{ 'update:modelValue': [value: AutomationAction] }>()
const { t } = useI18n()
const { home } = useAutomationContext()
const id = useId()

const set = (change: object) =>
  emit('update:modelValue', { ...props.modelValue, ...change } as AutomationAction)
const scenes = computed(() => home.scenes.value.map((scene) => ({ value: scene.id, label: scene.name })))
</script>

<template>
  <CommandFields
    v-if="modelValue.type === 'command'"
    :model-value="modelValue"
    @update:model-value="(command) => set(command)"
  />
  <template v-else-if="modelValue.type === 'scene'">
    <ChoiceField
      v-if="scenes.length > 0"
      class="sm:max-w-sm"
      :model-value="modelValue.sceneId || undefined"
      :label="t('automations.fields.scene')"
      :options="scenes"
      :placeholder="t('schema.choose')"
      @update:model-value="(sceneId) => set({ sceneId })"
    />
    <p v-else class="text-sm text-muted-foreground">{{ t('automations.scenes.none') }}</p>
  </template>
  <DurationField
    v-else-if="modelValue.type === 'delay'"
    :model-value="modelValue.seconds"
    :label="t('automations.fields.wait')"
    @update:model-value="(seconds) => set({ seconds })"
  />
  <ModeField
    v-else-if="modelValue.type === 'mode'"
    class="sm:max-w-sm"
    :model-value="modelValue.mode"
    :label="t('automations.fields.homeMode')"
    @update:model-value="(mode) => mode && set({ mode })"
  />
  <div v-else class="grid gap-2">
    <Label :for="id">{{ t('automations.fields.message') }}</Label>
    <Textarea
      :id="id"
      rows="2"
      :maxlength="MESSAGE_MAX"
      :model-value="modelValue.message"
      :aria-describedby="`${id}-help`"
      @update:model-value="(message) => set({ message: String(message) })"
    />
    <p :id="`${id}-help`" class="text-sm text-muted-foreground">{{ t('automations.fields.messageHelp') }}</p>
  </div>
  <div v-if="modelValue.type === 'command' || modelValue.type === 'scene'" class="flex items-center gap-3">
    <Switch
      :id="`${id}-continue`"
      :model-value="modelValue.continueOnError ?? false"
      @update:model-value="(continueOnError: boolean) => set({ continueOnError })"
    />
    <Label :for="`${id}-continue`" class="font-normal">{{ t('automations.fields.continueOnError') }}</Label>
  </div>
</template>
