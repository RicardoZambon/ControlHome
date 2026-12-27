<script setup lang="ts">
import type { AutomationRunDto } from '@controlhome/api-client'
import { ChevronDown } from '@lucide/vue'
import { useI18n } from 'vue-i18n'
import { formatDateTime } from '../../../lib/format'
import { useAutomationContext } from '../context'
import ConditionResult from './ConditionResult.vue'
import RunStatusBadge from './RunStatusBadge.vue'

/** The latest runs; each opens to what started it, what its conditions found and what each step did. */
defineProps<{ runs: readonly AutomationRunDto[] }>()
const { t, te, locale } = useI18n()
const { home, describe } = useAutomationContext()

const time = (value: string) => formatDateTime(value, locale.value, home.home.value?.timeZoneId)
const seconds = (value: string) =>
  new Intl.DateTimeFormat(locale.value, {
    timeStyle: 'medium',
    timeZone: home.home.value?.timeZoneId,
  }).format(new Date(value))
const stepStatus = (status: string) =>
  te(`automations.steps.${status}`) ? t(`automations.steps.${status}`) : status
</script>

<template>
  <p v-if="runs.length === 0" class="text-sm text-muted-foreground">{{ t('automations.runs.empty') }}</p>
  <ul v-else class="divide-y rounded-xl border bg-card" :aria-label="t('automations.runs.title')">
    <li v-for="run in runs" :key="run.id">
      <details class="group" data-slot="run">
        <summary
          class="flex cursor-pointer list-none flex-wrap items-center gap-x-3 gap-y-1 rounded-xl px-4 py-3 text-sm outline-none focus-visible:ring-2 focus-visible:ring-ring [&::-webkit-details-marker]:hidden"
        >
          <time :datetime="run.startedAtUtc" class="font-medium tabular-nums">{{
            time(run.startedAtUtc)
          }}</time>
          <RunStatusBadge :status="run.status" />
          <span class="min-w-0 flex-1 truncate text-muted-foreground max-sm:basis-full">
            {{ describe.triggerTrace(run.trace.trigger) }}
          </span>
          <ChevronDown
            class="size-4 shrink-0 text-muted-foreground transition-transform group-open:rotate-180"
            aria-hidden="true"
          />
        </summary>
        <div class="grid gap-4 px-4 pt-1 pb-4 text-sm">
          <p v-if="run.code" class="text-destructive">{{ describe.error(run.code) }}</p>
          <section v-if="run.trace.condition" class="grid gap-2">
            <h4 class="eyebrow">{{ t('automations.sections.conditions') }}</h4>
            <ConditionResult :trace="run.trace.condition" />
          </section>
          <section v-if="run.trace.steps.length > 0" class="grid gap-2">
            <h4 class="eyebrow">{{ t('automations.sections.actions') }}</h4>
            <ol class="grid gap-2">
              <li v-for="step in run.trace.steps" :key="step.index" class="grid gap-0.5" data-slot="step">
                <p>
                  {{ describe.stepTrace(step) }}
                  <span class="text-muted-foreground">
                    · {{ stepStatus(step.status) }} · {{ seconds(step.startedAtUtc) }}
                  </span>
                </p>
                <p v-if="step.code" class="text-destructive">{{ describe.error(step.code) }}</p>
              </li>
            </ol>
          </section>
        </div>
      </details>
    </li>
  </ul>
</template>
