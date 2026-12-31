import { listPeople, listScenes, type PersonDto, type SceneDto } from '@controlhome/api-client'
import { computed, shallowRef, watch } from 'vue'
import { unwrap } from '../../lib/problem'
import { fullEndpointName, useDevicesStore } from '../../stores/devices'
import { useHomeStore } from '../../stores/home'
import { useRealtimeStore } from '../../stores/realtime'
import type { HomeFacts } from './builder'

/** What the automation pages look things up in: devices, scenes and the home's place. */
export function useAutomationHome() {
  const devices = useDevicesStore()
  const homes = useHomeStore()
  const scenes = shallowRef<SceneDto[]>([])
  const people = shallowRef<PersonDto[]>([])
  const realtime = useRealtimeStore()

  let fetches = 0
  async function loadPeople(): Promise<void> {
    const current = ++fetches
    const list = unwrap(await listPeople())
    if (current === fetches) people.value = list
  }
  // A failed refresh keeps the list; the next change tries again.
  watch([() => realtime.peopleVersion, () => realtime.resyncCount], () => {
    loadPeople().catch(() => undefined)
  })

  async function load(): Promise<void> {
    const [sceneList] = await Promise.all([
      listScenes().then(unwrap),
      loadPeople(),
      devices.load(),
      homes.load(),
    ])
    if (devices.error) throw devices.error
    scenes.value = sceneList
  }

  const facts = computed<HomeFacts>(() => ({
    endpoints: new Map(devices.endpointEntries.map((entry) => [entry.endpoint.id, entry])),
    definitionOf: devices.definitionOf,
    scenes: new Map(scenes.value.map((scene) => [scene.id, scene])),
    people: new Map(people.value.map((person) => [person.id, person])),
    hasLocation: homes.home?.latitude != null && homes.home.longitude != null,
  }))

  const nameOf = (endpointId: string | null | undefined): string | undefined => {
    const entry = endpointId ? facts.value.endpoints.get(endpointId) : undefined
    return entry && fullEndpointName(entry.device, entry.endpoint)
  }

  return { load, facts, scenes, people, nameOf, home: computed(() => homes.home) }
}

export type AutomationHome = ReturnType<typeof useAutomationHome>

/** Calls `reload` when an automation, scene or run changed anywhere, and after the live connection was lost. */
export function onAutomationsChanged(reload: () => void): void {
  const realtime = useRealtimeStore()
  watch([() => realtime.automationsVersion, () => realtime.resyncCount], reload)
}
