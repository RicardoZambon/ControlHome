<script setup lang="ts">
import { Label, Switch } from '@controlhome/ui'
import { ShieldAlert } from '@lucide/vue'
import { useId } from 'vue'
import { useI18n } from 'vue-i18n'
import { useAutomationContext } from '../context'

/** Shown when safety-critical commands are used: an Admin allows them, and saving asks for the PIN. */
defineProps<{ modelValue: boolean; description: string; errors?: readonly string[] }>()
const emit = defineEmits<{ 'update:modelValue': [value: boolean] }>()
const { t } = useI18n()
const { describe } = useAutomationContext()
const id = useId()
</script>

<template>
  <section class="grid gap-3 rounded-xl border border-state-warn/50 bg-card p-4 sm:p-5">
    <div class="flex items-start gap-3">
      <ShieldAlert class="mt-0.5 size-5 shrink-0 text-state-warn" aria-hidden="true" />
      <div class="grid min-w-0 flex-1 gap-1">
        <Label :for="id">{{ t('automations.safety.allow') }}</Label>
        <p class="text-sm text-muted-foreground">{{ description }}</p>
      </div>
      <Switch
        :id="id"
        :model-value="modelValue"
        @update:model-value="(value: boolean) => emit('update:modelValue', value)"
      />
    </div>
    <p v-for="code in errors" :key="code" class="text-sm text-destructive" role="alert">
      {{ describe.error(code) }}
    </p>
  </section>
</template>
