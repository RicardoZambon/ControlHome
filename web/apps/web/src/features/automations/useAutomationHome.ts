import { listScenes, type SceneDto } from '@controlhome/api-client'
import { computed, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useSafetyPromptStore, type StepUpPrompt } from '../../components/safety/safetyPrompt'
import { errorCodeOf, unwrap } from '../../lib/problem'
import { fullEndpointName, useDevicesStore } from '../../stores/devices'
import { useHomeStore } from '../../stores/home'
import { useRealtimeStore } from '../../stores/realtime'
import type { HomeFacts } from './builder'

/** What the automation pages look things up in: devices, scenes and the home's place. */
export function useAutomationHome() {
  const devices = useDevicesStore()
  const homes = useHomeStore()
  const scenes = shallowRef<SceneDto[]>([])

  async function load(): Promise<void> {
    const [list] = await Promise.all([listScenes().then(unwrap), devices.load(), homes.load()])
    if (devices.error) throw devices.error
    scenes.value = list
  }

  const facts = computed<HomeFacts>(() => ({
    endpoints: new Map(devices.endpointEntries.map((entry) => [entry.endpoint.id, entry])),
    definitionOf: devices.definitionOf,
    scenes: new Map(scenes.value.map((scene) => [scene.id, scene])),
    hasLocation: homes.home?.latitude != null && homes.home.longitude != null,
  }))

  const nameOf = (endpointId: string | null | undefined): string | undefined => {
    const entry = endpointId ? facts.value.endpoints.get(endpointId) : undefined
    return entry && fullEndpointName(entry.device, entry.endpoint)
  }

  return { load, facts, scenes, nameOf, home: computed(() => homes.home) }
}

export type AutomationHome = ReturnType<typeof useAutomationHome>

/** Calls `reload` when an automation, scene or run changed anywhere, and after the live connection was lost. */
export function onAutomationsChanged(reload: () => void): void {
  const realtime = useRealtimeStore()
  watch([() => realtime.automationsVersion, () => realtime.resyncCount], reload)
}

/**
 * Runs a request that may need the person's safety PIN: asks for it once and sends the request again. `undefined` when
 * the person cancels.
 */
export function useStepUp() {
  const safety = useSafetyPromptStore()
  const { t } = useI18n()

  return async function withStepUp<T>(
    request: () => Promise<T>,
    prompt: StepUpPrompt,
  ): Promise<T | undefined> {
    try {
      return await request()
    } catch (error) {
      if (errorCodeOf(error) !== 'safety.step_up_required') throw error
      const granted = await safety.requestStepUp({ confirmLabel: t('safety.dialog.confirm'), ...prompt })
      return granted ? await request() : undefined
    }
  }
}
