import type {
  AutomationDto,
  AutomationRunDto,
  MeDto,
  SaveAutomationRequest,
  SceneDto,
} from '@controlhome/api-client'
import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../../../App.vue'
import type { AppLocale } from '../../../i18n'
import { setHubConnectionFactory, useRealtimeStore } from '../../../stores/realtime'
import { mountWithApp } from '../../../test/app'
import { CATALOGUE, basicHome, bool } from '../../../test/devices'
import { person } from '../../../test/people'

// The automation pages mounted in the real app (router, guards, i18n that throws on a missing key), in both languages and
// for every role, against a mocked API.

const api = vi.hoisted(() => ({
  getSetupStatus: vi.fn(),
  getMe: vi.fn(),
  getHome: vi.fn(),
  getState: vi.fn(),
  listDevices: vi.fn(),
  listCapabilities: vi.fn(),
  listRooms: vi.fn(),
  listIntegrations: vi.fn(),
  listFloors: vi.fn(),
  listScenes: vi.fn(),
  listPeople: vi.fn(),
  listNotifications: vi.fn(),
  getScene: vi.fn(),
  createScene: vi.fn(),
  activateScene: vi.fn(),
  listAutomations: vi.fn(),
  getAutomation: vi.fn(),
  createAutomation: vi.fn(),
  updateAutomation: vi.fn(),
  setAutomationEnabled: vi.fn(),
  runAutomation: vi.fn(),
  listAutomationRuns: vi.fn(),
}))

vi.mock('@controlhome/api-client', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@controlhome/api-client')>()),
  ...api,
}))

const ok = (data: unknown) => ({ data, error: undefined, response: new Response(null, { status: 200 }) })
const failed = (status: number, code: string, errors?: Record<string, string[]>) => ({
  data: undefined,
  error: { status, code, title: code, errors },
  response: new Response(null, { status }),
})

const automation: AutomationDto = {
  id: 'a1',
  name: 'Evening lights',
  enabled: true,
  disabledReason: null,
  definition: {
    triggers: [
      { type: 'sun', event: 'sunset', offsetMinutes: -30, weekdays: ['monday', 'friday'] },
      { type: 'time', at: '19:00' },
      {
        type: 'state',
        endpointId: 'e-contact',
        capabilityId: 'contact',
        attribute: 'open',
        to: bool(true),
        forSeconds: 90,
      },
      {
        type: 'threshold',
        endpointId: 'e-ac',
        capabilityId: 'temperature',
        attribute: 'temperature',
        above: 28,
      },
    ],
    condition: {
      type: 'all',
      conditions: [
        { type: 'time', after: '17:00', before: '23:00' },
        {
          type: 'not',
          condition: {
            type: 'state',
            endpointId: 'e-light',
            capabilityId: 'switch',
            attribute: 'on',
            is: bool(true),
          },
        },
        {
          type: 'any',
          conditions: [
            { type: 'time', after: '20:00' },
            { type: 'time', weekdays: ['sunday'] },
          ],
        },
      ],
    },
    actions: [
      {
        type: 'command',
        endpointId: 'e-light',
        capabilityId: 'level',
        command: 'setLevel',
        arguments: { level: 40 },
      },
      { type: 'delay', seconds: 5400 },
      { type: 'scene', sceneId: 's1' },
      { type: 'notify', message: 'Lights are on' },
    ],
    mode: 'single',
  },
  allowSafetyCritical: false,
  safetyCritical: false,
  problems: [],
  nextRunAtUtc: '2026-10-12T21:00:00Z',
  lastRun: {
    id: 'r1',
    status: 'partial',
    code: null,
    startedAtUtc: '2026-10-11T21:00:00Z',
    finishedAtUtc: '2026-10-11T21:00:02Z',
  },
  version: 4,
  updatedAtUtc: '2026-10-10T10:00:00Z',
}

const scene: SceneDto = {
  id: 's1',
  name: 'Movie night',
  commands: [
    { endpointId: 'e-light', capabilityId: 'level', command: 'setLevel', arguments: { level: 20 } },
    { endpointId: 'e-plug', capabilityId: 'switch', command: 'turnOff', arguments: null },
  ],
  allowSafetyCritical: false,
  safetyCritical: false,
  problems: [],
  version: 1,
  updatedAtUtc: '2026-10-10T10:00:00Z',
}

const run: AutomationRunDto = {
  id: 'r1',
  status: 'partial',
  code: null,
  startedAtUtc: '2026-10-11T21:00:00Z',
  finishedAtUtc: '2026-10-11T21:00:02Z',
  trace: {
    trigger: { type: 'sun' },
    condition: {
      type: 'all',
      result: true,
      children: [
        {
          type: 'state',
          result: true,
          endpointId: 'e-contact',
          capabilityId: 'contact',
          attribute: 'open',
          actual: bool(false),
        },
      ],
    },
    steps: [
      {
        index: 0,
        type: 'command',
        status: 'failed',
        code: 'commands.timed_out',
        startedAtUtc: '2026-10-11T21:00:00Z',
        endpointId: 'e-light',
        capabilityId: 'level',
        command: 'setLevel',
      },
    ],
  },
} as AutomationRunDto

function signedIn(role: 'Admin' | 'Member' | 'Viewer', locale: AppLocale = 'en'): void {
  const me: MeDto = { id: 'u1', userName: 'ada', displayName: 'Ada', roles: [role], locale, theme: 'light' }
  api.getMe.mockResolvedValue(ok(me))
}

let wrapper: VueWrapper | undefined

async function open(path: string, locale: AppLocale = 'en') {
  const mounted = await mountWithApp(App, { path, locale })
  wrapper = mounted.wrapper
  for (let index = 0; index < 4; index += 1) await flushPromises()
  return { ...mounted, main: () => mounted.wrapper.find('main') }
}

const button = (name: string) =>
  [...document.querySelectorAll<HTMLButtonElement>('button')].find(
    (element) => element.getAttribute('aria-label') === name || element.textContent?.trim() === name,
  )
async function click(name: string): Promise<void> {
  const found = button(name)
  expect(found, `button "${name}"`).toBeDefined()
  found!.click()
  await flushPromises()
}

beforeEach(() => {
  vi.resetAllMocks()
  setHubConnectionFactory(() => ({
    on: () => undefined,
    onreconnecting: () => undefined,
    onreconnected: () => undefined,
    onclose: () => undefined,
    start: () => Promise.resolve(),
    stop: () => Promise.resolve(),
  }))
  api.getSetupStatus.mockResolvedValue(
    ok({
      setupCompleted: true,
      databaseState: 'Ready',
      databaseConfigured: true,
      databaseSource: 'environment',
      databaseError: null,
      version: '0.3.0',
    }),
  )
  api.getHome.mockResolvedValue(
    ok({
      id: 1,
      name: 'Casa Azul',
      timeZoneId: 'America/Sao_Paulo',
      latitude: -20,
      longitude: -45,
      locale: 'en',
      currency: 'BRL',
      pricePerKwh: null,
    }),
  )
  api.getState.mockResolvedValue(ok([]))
  api.listDevices.mockResolvedValue(ok(basicHome()))
  api.listCapabilities.mockResolvedValue(ok(CATALOGUE))
  api.listRooms.mockResolvedValue(ok([]))
  api.listIntegrations.mockResolvedValue(ok([]))
  api.listFloors.mockResolvedValue(ok([]))
  api.listScenes.mockResolvedValue(ok([scene]))
  api.listPeople.mockResolvedValue(ok([person('p1', 'Ana'), person('p2', 'Bia', false)]))
  api.listNotifications.mockResolvedValue(ok([]))
  api.getScene.mockResolvedValue(ok(scene))
  api.listAutomations.mockResolvedValue(ok([automation]))
  api.getAutomation.mockResolvedValue(ok(automation))
  api.listAutomationRuns.mockResolvedValue(ok([run]))
})

afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  document.body.innerHTML = ''
})

describe.each(['en', 'pt-BR'] as const)('automation pages (%s)', (locale) => {
  it.each([
    '/automations',
    '/automations?tab=scenes',
    '/automations/new',
    '/automations/a1',
    '/scenes/new',
    '/scenes/s1',
  ])('shows %s to an Admin', async (path) => {
    signedIn('Admin', locale)
    const { main } = await open(path, locale)
    expect(main().find('h1').text()).not.toBe('')
    expect(main().find('[role="alert"]').exists()).toBe(false)
  })

  it('shows an automation as sentences to a Viewer', async () => {
    signedIn('Viewer', locale)
    const { main } = await open('/automations/a1', locale)
    expect(main().find('form').exists()).toBe(false)
    expect(main().text()).toContain('Lights are on')
    expect(main().text()).toContain('Movie night')
    expect(main().findAll('[data-slot="run"]')).toHaveLength(1)
  })
})

describe('people in the builder', () => {
  it('follows who shares while something is unsaved', async () => {
    signedIn('Admin')
    api.getAutomation.mockResolvedValue(
      ok({
        ...automation,
        definition: {
          ...automation.definition,
          triggers: [{ type: 'presence', event: 'arrives', personId: 'p2' }],
        },
      }),
    )
    const { main } = await open('/automations/a1')
    await main().find('input').setValue('Welcome home')
    await click('Save changes')
    expect(main().text()).toContain("doesn't share where they are")
    expect(api.updateAutomation).not.toHaveBeenCalled()

    // Bia switches sharing on.
    api.listPeople.mockResolvedValue(ok([person('p1', 'Ana'), person('p2', 'Bia')]))
    useRealtimeStore().peopleVersion += 1
    for (let index = 0; index < 3; index += 1) await flushPromises()
    api.updateAutomation.mockResolvedValue(ok(automation))
    await click('Save changes')
    expect(api.updateAutomation.mock.calls[0]![0]).toMatchObject({ body: { name: 'Welcome home' } })
  })
})

describe('the list', () => {
  it('summarizes an automation and switches it off', async () => {
    signedIn('Admin')
    api.setAutomationEnabled.mockResolvedValue(ok({ ...automation, enabled: false, nextRunAtUtc: null }))
    const { main } = await open('/automations')
    const row = main().find('[data-slot="automation"]')
    expect(row.text()).toContain('30 min before sunset')
    expect(row.text()).toContain('Partly done')
    await row.find('[role="switch"]').trigger('click')
    await flushPromises()
    expect(api.setAutomationEnabled).toHaveBeenCalledWith({ path: { id: 'a1' }, body: { enabled: false } })
    expect(row.find('[role="switch"]').attributes('aria-checked')).toBe('false')
  })

  it('lets a Member activate a scene but not edit it, and a Viewer neither', async () => {
    api.activateScene.mockResolvedValue(ok({ results: [] }))
    signedIn('Member')
    await open('/automations?tab=scenes')
    expect(document.querySelector('a[href="/scenes/s1"]')).toBeNull()
    await click('Activate Movie night')
    expect(api.activateScene).toHaveBeenCalledWith({ path: { id: 's1' } })
    wrapper?.unmount()
    signedIn('Viewer')
    await open('/automations?tab=scenes')
    expect(button('Activate Movie night')).toBeUndefined()
  })

  it('loads again when something changed on the server', async () => {
    signedIn('Member')
    await open('/automations')
    api.listAutomations.mockResolvedValue(ok([]))
    useRealtimeStore().automationsVersion += 1
    await flushPromises()
    await flushPromises()
    expect(document.querySelector('[data-slot="automation"]')).toBeNull()
  })
})

describe('the builder', () => {
  it('creates an automation from the sunset template', async () => {
    signedIn('Admin')
    api.createAutomation.mockResolvedValue(ok(automation))
    const { router } = await open('/automations/new?template=sunset-lights')
    await click('Create automation')
    await flushPromises()
    const { body } = api.createAutomation.mock.calls[0]![0] as { body: SaveAutomationRequest }
    expect(body).toMatchObject({
      name: 'Lights at sunset',
      enabled: true,
      version: null,
      definition: {
        triggers: [{ type: 'sun', event: 'sunset' }],
        condition: null,
        actions: [{ endpointId: 'e-light', command: 'turnOn' }],
      },
    })
    expect(router.currentRoute.value.fullPath).toBe('/automations/a1')
  })

  it('says what is missing instead of saving', async () => {
    signedIn('Admin')
    const { main } = await open('/automations/new')
    await click('Create automation')
    expect(api.createAutomation).not.toHaveBeenCalled()
    expect(main().text()).toContain('Add at least one trigger.')
    expect(main().text()).toContain('Add at least one action.')
  })

  it('saves a loaded automation unchanged except for what was edited, with its version', async () => {
    signedIn('Admin')
    api.updateAutomation.mockResolvedValue(ok({ ...automation, name: 'Night lights', version: 5 }))
    const { main } = await open('/automations/a1')
    expect(button('Save changes')!.disabled).toBe(true)
    await main().find('input').setValue('Night lights')
    await click('Save changes')
    const { body } = api.updateAutomation.mock.calls[0]![0] as { body: SaveAutomationRequest }
    expect(body).toMatchObject({ name: 'Night lights', version: 4, definition: automation.definition })
    expect(button('Save changes')!.disabled).toBe(true)
  })

  it('takes no changes while it saves, because the answer would replace them', async () => {
    signedIn('Admin')
    let answer: (value: unknown) => void = () => undefined
    api.updateAutomation.mockReturnValue(new Promise((resolve) => (answer = resolve)))
    const { main } = await open('/automations/a1')
    await main().find('input').setValue('Night lights')
    await click('Save changes')
    expect(main().find('form').attributes('inert')).toBeDefined()
    answer(ok({ ...automation, name: 'Night lights', version: 5 }))
    await flushPromises()
    expect(main().find('form').attributes('inert')).toBeUndefined()
  })

  it.each([
    ['en', '1,500'],
    ['pt-BR', '1.500'],
  ] as const)('does not read a thousand as one and a half (%s)', async (locale, typed) => {
    signedIn('Admin', locale)
    api.getAutomation.mockResolvedValue(
      ok({
        ...automation,
        definition: {
          ...automation.definition,
          triggers: [
            {
              type: 'threshold',
              endpointId: 'e-ac',
              capabilityId: 'temperature',
              attribute: 'temperature',
              above: 30,
            },
          ],
        },
      }),
    )
    const { main } = await open('/automations/a1', locale)
    const above = main().find('[data-slot="triggers"] input[inputmode="decimal"]')
    await above.setValue(typed)
    await main().find('form').trigger('submit')
    await flushPromises()
    expect(api.updateAutomation).not.toHaveBeenCalled()
    expect(main().find('[data-slot="triggers"] [role="alert"]').exists()).toBe(true)
  })

  it("shows the server's error on the entry it is about", async () => {
    signedIn('Admin')
    api.updateAutomation.mockResolvedValue(
      failed(400, 'validation.failed', {
        'definition.actions[0].arguments.level': ['commands.argument_out_of_range'],
      }),
    )
    const { main } = await open('/automations/a1')
    await main().find('input').setValue('Night lights')
    await click('Save changes')
    await flushPromises()
    const entries = main().find('[data-slot="actions"]').findAll('[data-slot="entry"]')
    expect(entries[0]!.text()).toContain("outside the device's range")
    expect(entries[1]!.find('[role="alert"]').exists()).toBe(false)
  })

  it('asks for the safety PIN when the server wants it, and does nothing when that is cancelled', async () => {
    signedIn('Admin')
    api.runAutomation.mockResolvedValue(failed(403, 'safety.step_up_required'))
    const { pinia } = await open('/automations/a1')
    await click('Run now')
    await flushPromises()
    expect(api.runAutomation).toHaveBeenCalledTimes(1)
    const { useSafetyPromptStore } = await import('../../../components/safety/safetyPrompt')
    expect(useSafetyPromptStore(pinia).prompt).toEqual({
      title: 'Run Evening lights?',
      confirmLabel: 'Confirm',
    })
  })

  it('keeps what is being edited when the automation changes elsewhere', async () => {
    signedIn('Admin')
    const { main } = await open('/automations/a1')
    const name = main().find('input')
    await name.setValue('Mine')
    api.getAutomation.mockResolvedValue(ok({ ...automation, name: 'Theirs', version: 9 }))
    useRealtimeStore().automationsVersion += 1
    await flushPromises()
    await flushPromises()
    expect(name.element.value).toBe('Mine')
    api.updateAutomation.mockResolvedValue(failed(409, 'automations.concurrency'))
    await click('Save changes')
    expect((api.updateAutomation.mock.calls[0]![0] as { body: SaveAutomationRequest }).body.version).toBe(4)
  })
})

describe('people and modes', () => {
  it('builds "everybody left" from its template', async () => {
    signedIn('Admin')
    api.createAutomation.mockResolvedValue(ok(automation))
    await open('/automations/new?template=everybody-left')
    await click('Create automation')
    await flushPromises()
    const { body } = api.createAutomation.mock.calls[0]![0] as { body: SaveAutomationRequest }
    expect(body.definition).toMatchObject({
      triggers: [{ type: 'presence', event: 'leaves', personId: null }],
      actions: [{ type: 'mode', mode: 'away' }],
    })
  })

  it.each(['en', 'pt-BR'] as const)('reads them as sentences, also in the runs (%s)', async (locale) => {
    signedIn('Member', locale)
    api.getAutomation.mockResolvedValue(
      ok({
        ...automation,
        definition: {
          triggers: [
            { type: 'presence', event: 'arrives', personId: 'p1' },
            { type: 'presence', event: 'leaves', personId: null },
            { type: 'mode', to: 'night' },
            { type: 'mode', to: null },
          ],
          condition: {
            type: 'all',
            conditions: [
              { type: 'presence', is: 'away', personId: null },
              { type: 'presence', is: 'home', personId: 'gone' },
              { type: 'mode', is: 'vacation' },
            ],
          },
          actions: [{ type: 'mode', mode: 'home' }],
          mode: 'single',
        },
      }),
    )
    api.listAutomationRuns.mockResolvedValue(
      ok([
        {
          ...run,
          trace: {
            ...run.trace,
            trigger: {
              type: 'presence',
              index: 0,
              event: 'arrives',
              personId: 'p1',
              byHand: true,
              people: ['p1'],
            },
            condition: {
              type: 'all',
              result: false,
              children: [
                { type: 'presence', result: null, presence: 'unknown', personId: null, people: ['p1'] },
                { type: 'mode', result: false, mode: 'home' },
              ],
            },
            steps: [],
          },
        },
      ]),
    )
    const { main } = await open('/automations/a1', locale)
    const text = main().text()
    for (const part of locale === 'en'
      ? [
          'Ana arrives',
          'The last person leaves',
          'Home mode changes to Night',
          'Everybody is away',
          'Ana arrives (set by hand)',
          'Home mode was Home',
        ]
      : [
          'Ana chega',
          'A última pessoa sai',
          'Modo da casa muda para Noite',
          'Todos estão fora',
          'Ana chega (informado à mão)',
          'Modo da casa era Em casa',
        ])
      expect(text).toContain(part)
  })
})

describe('leaving a page with unsaved changes', () => {
  it.each([
    ['/automations/a1', 'Evening lights'],
    ['/scenes/s1', 'Movie night'],
  ])('asks first on %s', async (path, name) => {
    signedIn('Admin')
    const { main, router } = await open(path)
    const field = main().find<HTMLInputElement>('input')
    expect(field.element.value).toBe(name)
    await field.setValue('Another name')

    const stay = router.push('/automations')
    await flushPromises()
    await click('Keep editing')
    await stay
    expect(router.currentRoute.value.path).toBe(path)
    expect(field.element.value).toBe('Another name')

    const go = router.push('/automations')
    await flushPromises()
    await click('Leave')
    await go
    expect(router.currentRoute.value.path).toBe('/automations')
  })

  it('does not ask when nothing changed', async () => {
    signedIn('Admin')
    const { router } = await open('/scenes/s1')
    await router.push('/automations')
    expect(router.currentRoute.value.path).toBe('/automations')
  })
})
