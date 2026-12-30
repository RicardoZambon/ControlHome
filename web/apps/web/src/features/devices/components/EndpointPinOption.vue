<script setup lang="ts">
import { setEndpointPin, type DeviceSummaryDto, type EndpointDto } from '@controlhome/api-client'
import { Switch, toast } from '@controlhome/ui'
import { computed, ref, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import { useSafetyPromptStore } from '../../../components/safety/safetyPrompt'
import { isSafetyCritical } from '../../../composables/useCommand'
import { useProblem } from '../../../composables/useProblem'
import { errorCodeOf, unwrap } from '../../../lib/problem'
import { endpointName, useDevicesStore } from '../../../stores/devices'

/**
 * "Ask for the safety PIN" for one control (Admins): for a gate or door the app cannot recognize, such as one on a plain
 * relay. Shown for switches, covers and vendor-specific commands that do not ask for the PIN by themselves; a cover that
 * opens without one says so. Turning it off asks for the PIN first.
 */
const props = defineProps<{
  device: Pick<DeviceSummaryDto, 'name' | 'endpoints' | 'deviceClass'>
  endpoint: EndpointDto
}>()
const emit = defineEmits<{ saved: [endpoint: EndpointDto] }>()

const CAPABILITIES = new Set(['switch', 'cover', 'generic'])

const { t } = useI18n()
const devices = useDevicesStore()
const safety = useSafetyPromptStore()
const problem = useProblem()
const id = useId()
const busy = ref(false)

const name = computed(() => endpointName(props.device, props.endpoint))
/** The commands the option would add the PIN to. */
const open = computed(() =>
  props.endpoint.capabilities
    .filter((capability) => !capability.retired && CAPABILITIES.has(capability.capabilityId))
    .filter((capability) =>
      devices
        .definitionOf(capability)
        ?.commands.some(
          (command) => !command.failSafe && !isSafetyCritical(command, props.device.deviceClass),
        ),
    ),
)
const shown = computed(() => props.endpoint.requiresPin || open.value.length > 0)
const opensFreely = computed(
  () => !props.endpoint.requiresPin && open.value.some((capability) => capability.capabilityId === 'cover'),
)

async function save(requiresPin: boolean): Promise<void> {
  if (busy.value) return
  busy.value = true
  try {
    const send = async () =>
      unwrap(await setEndpointPin({ path: { id: props.endpoint.id }, body: { requiresPin } }))
    let saved: EndpointDto
    try {
      saved = await send()
    } catch (error) {
      if (errorCodeOf(error) !== 'safety.step_up_required') throw error
      const granted = await safety.requestStepUp({
        title: t('devices.pin.confirm', { name: name.value }),
        confirmLabel: t('devices.pin.confirmAction'),
      })
      if (!granted) return
      saved = await send()
    }
    emit('saved', saved)
    toast.success(t(saved.requiresPin ? 'devices.pin.on' : 'devices.pin.off', { name: name.value }))
  } catch (error) {
    problem.toastError(error)
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div
    v-if="shown"
    class="mt-4 flex items-center justify-between gap-4 rounded-2xl border bg-card px-5 py-4 shadow-xs"
    data-slot="endpoint-pin"
  >
    <div class="grid gap-1">
      <label :for="id" class="font-medium">{{ t('devices.pin.title') }}</label>
      <p :id="`${id}-help`" class="text-sm text-muted-foreground">
        <strong v-if="opensFreely" class="font-medium text-foreground">{{ t('devices.pin.cover') }}</strong>
        {{ t(endpoint.requiresPin ? 'devices.pin.helpOn' : 'devices.pin.help') }}
      </p>
    </div>
    <Switch
      :id="id"
      :model-value="endpoint.requiresPin"
      :disabled="busy"
      :aria-describedby="`${id}-help`"
      @update:model-value="(value) => save(value === true)"
    />
  </div>
</template>
