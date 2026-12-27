<script setup lang="ts">
import { Badge, cn } from '@controlhome/ui'
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { TONES } from '../../../components/devices/tone'
import type { Tone } from '../../../components/devices/deviceState'

/** How a run ended. */
const props = defineProps<{ status: string }>()
const { t, te } = useI18n()

const RUN_TONES: Record<string, Tone> = {
  running: 'info',
  completed: 'on',
  partial: 'warn',
  failed: 'danger',
  refused: 'danger',
  interrupted: 'warn',
}
const tone = computed(() => RUN_TONES[props.status] ?? 'neutral')
</script>

<template>
  <Badge variant="outline" data-slot="run-status" :data-status="status">
    <span aria-hidden="true" :class="cn('size-1.5 rounded-full', TONES[tone].dot)" />
    {{ te(`automations.status.${status}`) ? t(`automations.status.${status}`) : status }}
  </Badge>
</template>
