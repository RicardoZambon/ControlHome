<script setup lang="ts">
import type { ConditionTrace } from '@controlhome/api-client'
import { Check, CircleHelp, X } from '@lucide/vue'
import { useI18n } from 'vue-i18n'
import { useAutomationContext } from '../context'

/** A condition of a run with what was found, and the conditions inside it. */
defineOptions({ name: 'ConditionResult' })
defineProps<{ trace: ConditionTrace }>()
const { t } = useI18n()
const { describe } = useAutomationContext()
</script>

<template>
  <div class="grid gap-1.5">
    <p class="flex items-start gap-2">
      <Check v-if="trace.result === true" class="mt-0.5 size-4 shrink-0 text-state-on" aria-hidden="true" />
      <X
        v-else-if="trace.result === false"
        class="mt-0.5 size-4 shrink-0 text-destructive"
        aria-hidden="true"
      />
      <CircleHelp v-else class="mt-0.5 size-4 shrink-0 text-muted-foreground" aria-hidden="true" />
      <span>
        {{ describe.conditionTrace(trace) }}
        <span class="text-muted-foreground">
          ·
          {{
            t(
              `automations.results.${trace.result === true ? 'met' : trace.result === false ? 'notMet' : 'unknown'}`,
            )
          }}
        </span>
      </span>
    </p>
    <div v-if="trace.children?.length" class="ml-6 grid gap-1.5 border-l pl-3">
      <ConditionResult v-for="(child, index) in trace.children" :key="index" :trace="child" />
    </div>
  </div>
</template>
