import type { DeviceDetailDto, DeviceSummaryDto, MeDto } from '@controlhome/api-client'
import { flushPromises } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../../../App.vue'
import { useSafetyPromptStore } from '../../../components/safety/safetyPrompt'
import type { AppLocale } from '../../../i18n'
import { mountWithApp } from '../../../test/app'
import { CATALOGUE, INTEGRATIONS, OBSERVED, ROOMS, basicHome, fridge, tv } from '../../../test/devices'

// The device pages mounted in the real app (router, guards, i18n that throws on a missing
// key), in both languages and for each role, against a mocked API.

const api = vi.hoisted(() => ({
  getSetupStatus: vi.fn(),
  getMe: vi.fn(),
  getHome: vi.fn(),
  listDevices: vi.fn(),
  listCapabilities: vi.fn(),
  listRooms: vi.fn(),
  listIntegrations: vi.fn(),
  getDevice: vi.fn(),
  sendCommand: vi.fn(),
  setEndpointFavorite: vi.fn(),
  setEndpointPin: vi.fn(),
  replaceDevice: vi.fn(),
  getAttributeHistory: vi.fn(),
  listEnergyHourly: vi.fn(),
}))

vi.mock('@controlhome/api-client', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@controlhome/api-client')>()),
  ...api,
}))

// jsdom lays nothing out, so ECharts can't draw: a stand-in that shows how many points a chart was given.
vi.mock('vue-echarts', async () => {
  const { defineComponent, h } = await import('vue')
  return {
    default: defineComponent({
      name: 'VChart',
      props: { option: { type: Object, required: true } },
      setup: (props) => () =>
        h('div', {
          'data-slot': 'vchart',
          'data-series': JSON.stringify(
            (props.option.series as { name?: string; data: unknown[] }[]).map((entry) => entry.data.length),
          ),
        }),
    }),
  }
})

const ok = (data: unknown, status = 200) => ({
  data,
  error: undefined,
  response: new Response(null, { status }),
})

function detail(device: DeviceSummaryDto): DeviceDetailDto {
  return {
    ...device,
    integrationName: 'Simulated home',
    connectorKey: 'simulated',
    externalId: device.id.replace('d-', '') + '-1',
    manufacturer: 'ControlHome',
    model: 'Simulated',
    firmware: '1.0.0',
    connections: { mac: '02:00:00:00:2A:01' },
    createdAtUtc: OBSERVED,
    children: [],
  }
}

function signedIn(role: 'Admin' | 'Member' | 'Viewer', locale: AppLocale): void {
  const me: MeDto = { id: 'u1', userName: 'ada', displayName: 'Ada', roles: [role], locale, theme: 'light' }
  api.getMe.mockResolvedValue(ok(me))
}

/** jsdom lays nothing out: gives an element the box it would have on screen. */
function stubBox(element: Element, box: { left: number; top: number; width: number; height: number }): void {
  const rect = { ...box, x: box.left, y: box.top, right: box.left + box.width, bottom: box.top + box.height }
  element.getBoundingClientRect = () => ({ ...rect, toJSON: () => rect }) as DOMRect
}

/** One finger (pointer 7) touching, moving on, lifting from or being taken off `element` by a scroll. */
function touch(
  element: Element,
  type: 'pointerdown' | 'pointermove' | 'pointerup' | 'pointercancel',
  clientX: number,
  clientY: number,
): void {
  element.dispatchEvent(
    new PointerEvent(type, {
      pointerId: 7,
      pointerType: 'touch',
      button: 0,
      clientX,
      clientY,
      bubbles: true,
    }),
  )
}

async function open(path: string, locale: AppLocale = 'en') {
  const mounted = await mountWithApp(App, { path, locale })
  await flushPromises()
  await flushPromises()
  return mounted
}

beforeEach(() => {
  vi.resetAllMocks()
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
      latitude: null,
      longitude: null,
      locale: 'en',
      currency: 'BRL',
      pricePerKwh: null,
    }),
  )
  api.listDevices.mockResolvedValue(ok(basicHome()))
  api.listCapabilities.mockResolvedValue(ok(CATALOGUE))
  api.listRooms.mockResolvedValue(ok(ROOMS))
  api.listIntegrations.mockResolvedValue(ok(INTEGRATIONS))
  api.getDevice.mockImplementation(({ path }: { path: { id: string } }) =>
    Promise.resolve(ok(detail(basicHome().find((device) => device.id === path.id)!))),
  )
})

afterEach(() => {
  document.body.innerHTML = ''
})

describe.each(['en', 'pt-BR'] as const)('devices page (%s)', (locale) => {
  it('shows every device as a tile, grouped by room, with its state', async () => {
    signedIn('Admin', locale)
    const { wrapper } = await open('/devices', locale)
    expect(wrapper.find('h1').text()).toBe(locale === 'en' ? 'Devices' : 'Dispositivos')
    const groups = wrapper.findAll('[data-slot="room-group"] h2').map((heading) => heading.text())
    expect(groups).toEqual(['Living room', 'Kitchen', 'Bedroom', locale === 'en' ? 'No room' : 'Sem cômodo'])
    const tiles = wrapper.findAll('[data-slot="device-tile"]')
    expect(tiles).toHaveLength(5)
    const states = tiles.map((tile) => tile.get('[data-slot="tile-state"]').text())
    expect(states[0]).toContain(locale === 'en' ? 'On' : 'Ligado')
    expect(states[0]).toContain('80%')
    expect(states[2]).toContain(locale === 'en' ? 'Cooling to 22\u00a0°C' : 'Resfriando até 22\u00a0°C')
    expect(states[4]).toContain(locale === 'en' ? 'Locked' : 'Trancada')
    expect(tiles[0]!.attributes('data-tone')).toBe('on')
    // Each tile opens its device.
    expect(tiles[0]!.get('a').attributes('href')).toBe('/devices/d-light')
    wrapper.unmount()
  })
})

describe('devices page', () => {
  it('gives Members and Admins quick actions, Viewers only the states', async () => {
    signedIn('Member', 'en')
    const member = await open('/devices')
    expect(member.wrapper.findAll('[data-slot="device-tile"] [role="switch"]')).toHaveLength(3)
    expect(member.wrapper.find('[data-slot="lock-quick"]').exists()).toBe(true)
    // Not an Admin: no way to the integrations.
    expect(member.wrapper.find('a[href="/integrations"]').exists()).toBe(false)
    member.wrapper.unmount()

    signedIn('Viewer', 'en')
    const viewer = await open('/devices')
    expect(viewer.wrapper.findAll('[data-slot="device-tile"]')).toHaveLength(5)
    expect(viewer.wrapper.findAll('[data-slot="device-tile"] button')).toHaveLength(0)
    viewer.wrapper.unmount()
  })

  it('switches a light from its tile, optimistically', async () => {
    signedIn('Member', 'en')
    api.sendCommand.mockResolvedValue(ok({ commandId: 'c1' }, 202))
    const { wrapper } = await open('/devices')
    const power = wrapper.get('[data-slot="device-tile"] [role="switch"]')
    expect(power.attributes('aria-label')).toBe('Power, Living room light')
    expect(power.attributes('aria-checked')).toBe('true')
    await power.trigger('click')
    expect(power.attributes('aria-checked')).toBe('false')
    await flushPromises()
    expect(api.sendCommand).toHaveBeenCalledWith(
      expect.objectContaining({
        path: { id: 'e-light' },
        body: expect.objectContaining({ capabilityId: 'switch', command: 'turnOff', arguments: null }),
      }),
    )
    wrapper.unmount()
  })

  it('filters by room through the address', async () => {
    signedIn('Admin', 'en')
    const { wrapper } = await open('/devices?room=12')
    expect(wrapper.findAll('[data-slot="device-tile"]')).toHaveLength(1)
    expect(wrapper.text()).toContain('Bedroom air conditioner')
    expect(wrapper.text()).toContain('Clear filters')
    wrapper.unmount()
  })

  it('without devices, sends Admins to the integrations', async () => {
    api.listDevices.mockResolvedValue(ok([]))
    signedIn('Admin', 'en')
    const admin = await open('/devices')
    expect(admin.wrapper.get('#devices-empty').text()).toBe('No devices yet')
    expect(admin.wrapper.get('section[aria-labelledby="devices-empty"] a').attributes('href')).toBe(
      '/integrations',
    )
    admin.wrapper.unmount()

    signedIn('Member', 'en')
    const member = await open('/devices')
    expect(member.wrapper.text()).toContain('which an administrator sets up')
    expect(member.wrapper.find('a[href="/integrations"]').exists()).toBe(false)
    member.wrapper.unmount()
  })

  it('is in everyone’s navigation; Integrations only in the Admins’', async () => {
    signedIn('Member', 'en')
    const member = await open('/devices')
    const nav = member.wrapper.get('nav[aria-label="Main navigation"]')
    expect(nav.find('a[href="/devices"]').exists()).toBe(true)
    expect(nav.find('a[href="/integrations"]').exists()).toBe(false)
    member.wrapper.unmount()

    signedIn('Admin', 'en')
    const admin = await open('/devices')
    expect(
      admin.wrapper.get('nav[aria-label="Main navigation"]').find('a[href="/integrations"]').exists(),
    ).toBe(true)
    // The phones' tab bar keeps the main pages only.
    const tabs = admin.wrapper.get('nav[aria-label="Sections"]')
    expect(tabs.find('a[href="/devices"]').exists()).toBe(true)
    expect(tabs.find('a[href="/integrations"]').exists()).toBe(false)
    admin.wrapper.unmount()
  })
})

describe.each(['en', 'pt-BR'] as const)('device page (%s)', (locale) => {
  it('shows the controls of each capability, the readings and the attributes', async () => {
    signedIn('Admin', locale)
    const { wrapper } = await open('/devices/d-ac', locale)
    expect(wrapper.find('h1').text()).toBe('Bedroom air conditioner')
    expect(wrapper.get('[data-availability]').attributes('data-availability')).toBe('online')
    // One power model: the switch is the climate card's header toggle (no card of its own, no "Off" mode).
    expect(wrapper.find('[data-capability="switch"]').exists()).toBe(false)
    expect(
      wrapper.find('[data-capability="thermostat"] [data-slot="power-toggle"] [role="switch"]').exists(),
    ).toBe(true)
    const dial = wrapper.get('[data-capability="thermostat"] [role="slider"]')
    expect(dial.attributes('aria-valuenow')).toBe('22')
    expect(dial.attributes('aria-valuemin')).toBe('16')
    expect(dial.attributes('aria-valuemax')).toBe('30')
    // The constrained modes only (no "dry"), without "off"; the fan speeds as a second segmented row.
    expect(wrapper.findAll('[data-slot="thermostat-modes"] [data-slot="toggle-group-item"]')).toHaveLength(4)
    expect(wrapper.find('[data-slot="thermostat-fan"]').exists()).toBe(true)
    // The room temperature is on the dial, so no separate temperature card.
    expect(wrapper.findAll('[data-slot="reading"]')).toHaveLength(0)
    // The device info starts closed; its table holds every attribute.
    expect(wrapper.get('[data-slot="device-info"]').attributes('open')).toBeUndefined()
    expect(wrapper.findAll('[data-slot="attributes-table"] tbody tr')).toHaveLength(6)
    // Attribute ids are for Admins.
    expect(wrapper.get('[data-slot="attributes-table"]').text()).toContain('#7')
    // Breadcrumb: home › Devices › device.
    expect(wrapper.get('[data-slot="breadcrumb"]').find('a[href="/devices"]').exists()).toBe(true)
    wrapper.unmount()
  })
})

describe.each([
  ['en', 'Picture mode', 'Dynamic', 'Sound mode', 'Standard', 'Channel'],
  ['pt-BR', 'Modo de imagem', 'Dinâmico', 'Modo de som', 'Padrão', 'Canal'],
] as const)('a TV (%s)', (locale, picture, dynamic, sound, standard, channel) => {
  it('shows its vendor settings beside the media player, without the empty channel', async () => {
    api.listDevices.mockResolvedValue(ok([...basicHome(), tv()]))
    api.getDevice.mockResolvedValue(ok(detail(tv())))
    signedIn('Member', locale)
    const { wrapper } = await open('/devices/d-tv', locale)
    expect(wrapper.find('[data-capability="mediaPlayer"]').exists()).toBe(true)
    const settings = wrapper.get('[data-capability="generic"] [data-slot="generic-control"]').text()
    expect(settings).toContain(picture)
    expect(settings).toContain(dynamic)
    expect(settings).toContain(sound)
    expect(settings).toContain(standard)
    expect(settings).not.toContain(channel)
    wrapper.unmount()
  })
})

describe.each([
  ['en', 'Freezer', 'Replace', 'Target temperature', '-17.8', 'Door'],
  ['pt-BR', 'Congelador', 'Trocar', 'Temperatura desejada', '-17,8', 'Porta'],
] as const)('an appliance (%s)', (locale, freezer, replace, setpoint, freezerSetpoint, door) => {
  beforeEach(() => {
    api.listDevices.mockResolvedValue(ok([...basicHome(), fridge()]))
    api.getDevice.mockResolvedValue(ok(detail(fridge())))
  })

  it('is one tile in the grid', async () => {
    signedIn('Admin', locale)
    const { wrapper } = await open('/devices', locale)
    const names = wrapper.findAll('[data-slot="device-tile"]').map((tile) => tile.text())
    expect(names.filter((name) => name.includes('Kitchen fridge'))).toHaveLength(1)
    expect(wrapper.findAll('[data-slot="device-tile"]')).toHaveLength(6)
    wrapper.unmount()
  })

  it('shows its parts as sections, its settings translated and its metadata only in the device info', async () => {
    signedIn('Admin', locale)
    const { wrapper } = await open('/devices/d-fridge', locale)
    // main, freezer and ice maker; the endpoint the integration dropped is gone.
    const sections = wrapper.findAll('[data-slot="endpoint"]')
    expect(sections.map((section) => section.get('h2').text())).toEqual([
      'Kitchen fridge',
      freezer,
      locale === 'en' ? 'Ice maker 2' : 'Máquina de gelo 2',
    ])
    const settings = sections[0]!.get('[data-slot="generic-control"]').text()
    expect(settings).toContain(replace)
    expect(settings).not.toContain('Energy type')
    expect(settings).not.toContain('replaceable')
    expect(settings).not.toContain('Display message')
    // The freezer's setpoint shows its value, to a tenth of a degree.
    const field = sections[1]!.get('[data-slot="generic-control"] [data-slot="schema-field"]')
    expect(field.text()).toContain(setpoint)
    expect((field.get('input').element as HTMLInputElement).value).toBe(freezerSetpoint)
    // The ice maker has nothing but metadata in its generic part: no settings card at all.
    expect(sections[2]!.find('[data-slot="generic-control"]').exists()).toBe(false)
    // A fridge's contact is its door, not "door or window".
    expect(sections[0]!.get('[data-slot="readings"]').text()).toContain(door)
    expect(sections[0]!.get('[data-slot="readings"]').text()).not.toContain(
      locale === 'en' ? 'Door or window' : 'Porta ou janela',
    )
    // The device info still lists the metadata.
    expect(wrapper.get('[data-slot="attributes-table"]').text()).toContain('Energy type')
    wrapper.unmount()
  })
})

describe('device page', () => {
  it('Admins edit the device from its menu; Members mark favorites with the star', async () => {
    signedIn('Admin', 'en')
    const admin = await open('/devices/d-light')
    expect(admin.wrapper.find('button[aria-label="More actions"]').exists()).toBe(true)
    expect(admin.wrapper.get('[data-slot="favorite-toggle"]').attributes('aria-pressed')).toBe('false')
    // Ids only for Admins.
    expect(admin.wrapper.get('[data-slot="attributes-table"]').text()).toContain('#1')
    admin.wrapper.unmount()

    signedIn('Member', 'en')
    const light = basicHome()[0]!
    api.setEndpointFavorite.mockResolvedValue(ok({ ...light.endpoints[0]!, favorite: true }))
    const member = await open('/devices/d-light')
    expect(member.wrapper.find('button[aria-label="More actions"]').exists()).toBe(false)
    expect(member.wrapper.get('[data-slot="attributes-table"]').text()).not.toContain('#1')
    const favorite = member.wrapper.get('[data-slot="favorite-toggle"]')
    expect(favorite.attributes('aria-label')).toBe('Favorite')
    await favorite.trigger('click')
    await flushPromises()
    expect(api.setEndpointFavorite).toHaveBeenCalledWith({
      path: { id: 'e-light' },
      body: { favorite: true },
    })
    expect(member.wrapper.get('[data-slot="favorite-toggle"]').attributes('aria-pressed')).toBe('true')
    // Power sits in the brightness card's header.
    expect(member.wrapper.find('[data-capability="level"] [data-slot="power-toggle"]').exists()).toBe(true)
    member.wrapper.unmount()
  })

  it.each([
    ['en', 'Turn that option off first'],
    ['pt-BR', 'Desligue essa opção primeiro'],
  ] as const)('replacing a device warns when the PIN option could get lost (%s)', async (locale, refusal) => {
    signedIn('Admin', locale)
    const [light, plug] = basicHome()
    const show = async (change: Partial<DeviceSummaryDto>, requiresPin: boolean) => {
      const old = { ...plug!, ...change, endpoints: plug!.endpoints.map((e) => ({ ...e, requiresPin })) }
      api.getDevice.mockResolvedValue(ok(detail(old)))
      const { wrapper } = await open(`/devices/${old.id}`, locale)
      await wrapper.get('[data-slot="replace-device"]').trigger('click')
      await flushPromises()
      return wrapper
    }
    const warning = () => document.querySelector('[data-slot="replace-pin-warning"]')

    for (const [change, requiresPin] of [
      [{ possibleDuplicateIds: [light!.id] }, false],
      [{ isOrphaned: true }, true],
    ] as const) {
      const quiet = await show({ ...change } as Partial<DeviceSummaryDto>, requiresPin)
      expect(warning()).toBeNull()
      quiet.unmount()
    }

    const wrapper = await show({ possibleDuplicateIds: [light!.id] }, true)
    expect(warning()!.textContent).toContain('Simulated home')
    api.replaceDevice.mockResolvedValue({
      data: undefined,
      error: { code: 'devices.replace_loses_pin', status: 409 },
      response: new Response(null, { status: 409 }),
    })
    document.querySelector<HTMLElement>(`[data-candidate="${light!.id}"] [role="radio"]`)!.click()
    await flushPromises()
    document.querySelector<HTMLElement>('[data-slot="replace-confirm"]')!.click()
    await flushPromises()
    expect(document.querySelector('[role="dialog"] [role="alert"]')!.textContent).toContain(refusal)
    wrapper.unmount()
  })

  it.each([
    ['en', 'is gone'],
    ['pt-BR', 'sumiu'],
  ] as const)('Admins find the option of a control that is gone (%s)', async (locale, title) => {
    const plug = basicHome()[1]!
    const main = plug.endpoints[0]!
    const gone = {
      ...main,
      id: 'e-gone',
      key: 'l2',
      name: 'Gate',
      requiresPin: true,
      capabilities: main.capabilities.map((capability) => ({ ...capability, retired: true })),
    }
    api.getDevice.mockResolvedValue(ok(detail({ ...plug, endpoints: [main, gone] })))
    signedIn('Member', locale)
    const member = await open(`/devices/${plug.id}`, locale)
    expect(member.wrapper.find('[data-slot="lost-pin"]').exists()).toBe(false)
    member.wrapper.unmount()

    signedIn('Admin', locale)
    const { wrapper } = await open(`/devices/${plug.id}`, locale)
    const lost = wrapper.get('[data-slot="lost-pin"]')
    expect(lost.text()).toContain(title)
    expect(lost.text()).toContain('Gate')
    api.setEndpointPin.mockResolvedValueOnce(ok({ ...gone, requiresPin: false }))
    await lost.get('[role="switch"]').trigger('click')
    await flushPromises()
    expect(api.setEndpointPin).toHaveBeenLastCalledWith({
      path: { id: 'e-gone' },
      body: { requiresPin: false },
    })
    expect(wrapper.find('[data-slot="lost-pin"]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('Admins ask for the PIN on a control, and confirm with the PIN to stop asking', async () => {
    const plug = basicHome().find(
      (device) => device.endpoints[0]!.capabilities[0]!.capabilityId === 'switch',
    )!
    const endpoint = plug.endpoints[0]!
    signedIn('Member', 'en')
    const member = await open(`/devices/${plug.id}`)
    expect(member.wrapper.find('[data-slot="endpoint-pin"]').exists()).toBe(false)
    member.wrapper.unmount()

    signedIn('Admin', 'pt-BR')
    const { wrapper } = await open(`/devices/${plug.id}`, 'pt-BR')
    const toggle = () => wrapper.get('[data-slot="endpoint-pin"] [role="switch"]')
    expect(toggle().attributes('aria-checked')).toBe('false')

    api.setEndpointPin.mockResolvedValueOnce(ok({ ...endpoint, requiresPin: true }))
    await toggle().trigger('click')
    await flushPromises()
    expect(api.setEndpointPin).toHaveBeenLastCalledWith({
      path: { id: endpoint.id },
      body: { requiresPin: true },
    })
    expect(toggle().attributes('aria-checked')).toBe('true')

    // Off: the server wants the PIN first; cancelled, the protection stays.
    const refused = {
      data: undefined,
      error: { code: 'safety.step_up_required', status: 403 },
      response: new Response(null, { status: 403 }),
    }
    const safety = useSafetyPromptStore()
    api.setEndpointPin.mockResolvedValueOnce(refused)
    await toggle().trigger('click')
    await flushPromises()
    expect(safety.prompt?.title).toContain('Parar de pedir o PIN')
    safety.complete(false)
    await flushPromises()
    expect(api.setEndpointPin).toHaveBeenCalledTimes(2)
    expect(toggle().attributes('aria-checked')).toBe('true')

    api.setEndpointPin
      .mockResolvedValueOnce(refused)
      .mockResolvedValueOnce(ok({ ...endpoint, requiresPin: false }))
    await toggle().trigger('click')
    await flushPromises()
    safety.complete(true)
    await flushPromises()
    expect(api.setEndpointPin).toHaveBeenCalledTimes(4)
    expect(toggle().attributes('aria-checked')).toBe('false')
    wrapper.unmount()
  })

  it('a lock needs no such option: it always asks', async () => {
    signedIn('Admin', 'en')
    const lock = basicHome().find((device) => device.deviceClass === 'lock')!
    const { wrapper } = await open(`/devices/${lock.id}`)
    expect(wrapper.find('[data-slot="endpoint-pin"]').exists()).toBe(false)
    wrapper.unmount()
  })

  it('names the room its endpoints are in when the device itself has none (placed on a plan)', async () => {
    signedIn('Member', 'en')
    const placed = basicHome().map((device) =>
      device.id === 'd-contact'
        ? {
            ...device,
            endpoints: device.endpoints.map((endpoint) => ({ ...endpoint, roomId: 11, effectiveRoomId: 11 })),
          }
        : device,
    )
    api.listDevices.mockResolvedValue(ok(placed))
    api.getDevice.mockImplementation(({ path }: { path: { id: string } }) =>
      Promise.resolve(ok(detail(placed.find((device) => device.id === path.id)!))),
    )
    const contact = await open('/devices/d-contact')
    expect(contact.wrapper.get('[data-slot="device-room"]').text()).toBe('Kitchen · Ground floor')
    contact.wrapper.unmount()

    const lock = await open('/devices/d-lock')
    expect(lock.wrapper.get('[data-slot="device-room"]').text()).toBe('No room')
    lock.wrapper.unmount()
  })

  it('lets Members lock and unlock; a Viewer sees the state only', async () => {
    signedIn('Member', 'en')
    const member = await open('/devices/d-lock')
    expect(member.wrapper.get('[data-slot="lock-state"]').text()).toBe('Locked')
    // Locked: one quiet action, the one that needs the PIN.
    const actions = member.wrapper.findAll('[data-capability="lock"] button').map((button) => button.text())
    expect(actions).toEqual(['Unlock…'])
    member.wrapper.unmount()

    signedIn('Viewer', 'en')
    const viewer = await open('/devices/d-lock')
    expect(viewer.wrapper.get('[data-slot="lock-state"]').text()).toBe('Locked')
    expect(viewer.wrapper.findAll('[data-capability="lock"] button')).toHaveLength(0)
    expect(viewer.wrapper.text()).not.toContain('Unlock')
    viewer.wrapper.unmount()
  })

  it('on a touch screen, a finger on the dial or the brightness slider still scrolls the page', async () => {
    signedIn('Member', 'en')
    api.sendCommand.mockResolvedValue(ok({ commandId: 'c1' }, 202))
    const sent = () => api.sendCommand.mock.calls.map((call) => call[0].body)

    // The AC's dial (viewBox 240 × 240 drawn at 240 px; the ring has a radius of 96).
    const ac = await open('/devices/d-ac')
    const dial = document.querySelector<SVGSVGElement>('[data-slot="thermostat-dial"]')!
    stubBox(dial, { left: 0, top: 0, width: 240, height: 240 })
    const slider = ac.wrapper.get('[data-capability="thermostat"] [role="slider"]')
    // The reading in the middle is not a control.
    touch(dial, 'pointerdown', 120, 120)
    touch(dial, 'pointerup', 120, 120)
    // A swipe that starts on the ring and becomes a scroll changes nothing.
    touch(dial, 'pointerdown', 120, 24)
    touch(dial, 'pointermove', 121, 60)
    touch(dial, 'pointercancel', 121, 60)
    await flushPromises()
    expect(slider.attributes('aria-valuenow')).toBe('22')
    expect(api.sendCommand).not.toHaveBeenCalled()
    // A tap on the ring sets the target there (the top of the 16–30 °C dial).
    touch(dial, 'pointerdown', 120, 24)
    touch(dial, 'pointerup', 120, 24)
    await flushPromises()
    expect(sent()).toEqual([
      expect.objectContaining({ command: 'setTargetTemperature', arguments: { targetTemperature: 23 } }),
    ])
    ac.wrapper.unmount()
    api.sendCommand.mockClear()

    // The light's brightness (200 px wide, at 80%).
    const light = await open('/devices/d-light')
    const root = document.querySelector<HTMLElement>('[data-capability="level"] [data-slot="fill-slider"]')!
    stubBox(root, { left: 0, top: 0, width: 200, height: 44 })
    const track = root.firstElementChild!
    const thumb = light.wrapper.get('[data-capability="level"] [role="slider"]')
    // Up and down: the page scrolls (cancelled), or nothing happens (lifted elsewhere).
    touch(track, 'pointerdown', 100, 10)
    touch(track, 'pointermove', 103, 40)
    touch(track, 'pointercancel', 103, 40)
    touch(track, 'pointerdown', 100, 10)
    touch(track, 'pointermove', 102, 40)
    touch(track, 'pointerup', 102, 40)
    await flushPromises()
    expect(thumb.attributes('aria-valuenow')).toBe('80')
    expect(api.sendCommand).not.toHaveBeenCalled()
    // Sideways, it follows the finger and sends the value once, on release.
    touch(track, 'pointerdown', 100, 10)
    touch(track, 'pointermove', 110, 12)
    touch(track, 'pointermove', 120, 12)
    touch(track, 'pointerup', 120, 12)
    await flushPromises()
    // A tap sets the value where it landed (a quarter of the way along this light's 1–100% range).
    touch(track, 'pointerdown', 50, 10)
    touch(track, 'pointerup', 51, 10)
    await flushPromises()
    expect(sent()).toEqual([
      expect.objectContaining({ command: 'setLevel', arguments: { level: 60 } }),
      expect.objectContaining({ command: 'setLevel', arguments: { level: 26 } }),
    ])
    light.wrapper.unmount()
  })

  it('charts the recorded history up to now, and the energy used', async () => {
    signedIn('Member', 'en')
    // The plug's power is recorded (a measurement): statistics, then the raw changes since the last bucket.
    api.listCapabilities.mockResolvedValue(
      ok(
        CATALOGUE.map((capability) =>
          capability.id === 'power'
            ? {
                ...capability,
                attributes: capability.attributes.map((entry) => ({
                  ...entry,
                  recorded: true,
                  stateClass: 'measurement',
                })),
              }
            : capability,
        ),
      ),
    )
    const minute = 60_000
    // Within the last hour (the chart's window ends now).
    const bucket = Math.floor((Date.now() - 60 * minute) / (5 * minute)) * 5 * minute
    const at = (time: number, v: number, band?: [number, number]) => ({
      t: new Date(time).toISOString(),
      v,
      min: band?.[0] ?? null,
      max: band?.[1] ?? null,
      s: null,
    })
    api.getAttributeHistory.mockImplementation(({ query }: { query: { resolution: string } }) =>
      Promise.resolve(
        ok(
          query.resolution === 'raw'
            ? {
                attributeId: 4,
                resolution: 'raw',
                unit: 'W',
                points: [at(bucket + 10 * minute, 41), at(bucket + 12 * minute, 55)],
              }
            : {
                attributeId: 4,
                resolution: '5m',
                unit: 'W',
                points: [at(bucket, 40, [38, 44]), at(bucket + 5 * minute, 42, [40, 45])],
              },
        ),
      ),
    )
    api.listEnergyHourly.mockResolvedValue(
      ok([
        {
          endpointId: 'e-plug',
          hourStartUtc: '2026-10-21T10:00:00Z',
          wh: 120,
          source: 'counter',
          estimated: false,
        },
      ]),
    )

    const { wrapper } = await open('/devices/d-plug?tab=history')
    // The tab's charts load on their own (a separate chunk).
    // The chunk can take over a second to load on a busy machine: wait longer than vi.waitFor's 1 s default.
    const chunk = { timeout: 10_000 }
    const power = await vi.waitFor(
      () => wrapper.get('[data-slot="attribute-history"][data-attribute-id="4"]'),
      chunk,
    )
    await vi.waitFor(() => power.get('[data-slot="history-chart"]'), chunk)
    // The last 24 hours up to the server's now (the same window for every card), and the raw changes from the last
    // bucket's end on.
    type HistoryCall = { path: { id: number }; query: { from: string; to: string; resolution: string } }
    const first = (api.getAttributeHistory.mock.calls as unknown as [HistoryCall][])
      .map(([options]) => options)
      .find((options) => options.query.resolution === 'auto')!
    expect(first.path).toEqual({ id: 4 })
    expect(Date.parse(first.query.to) - Date.parse(first.query.from)).toBe(24 * 60 * minute)
    expect(Math.abs(Date.parse(first.query.to) - Date.now())).toBeLessThan(5 * minute)
    expect(api.getAttributeHistory).toHaveBeenCalledWith(
      expect.objectContaining({
        path: { id: 4 },
        query: { from: new Date(bucket + 10 * minute).toISOString(), to: first.query.to, resolution: 'raw' },
      }),
    )
    expect(power.get('[data-slot="history-chart"]').attributes('data-points')).toBe('4')
    // The band (min, range) follows the mean point for point, and both run on to the value now.
    expect(JSON.parse(power.get('[data-slot="vchart"]').attributes('data-series')!)).toEqual([5, 5, 5])
    expect(wrapper.get('[data-slot="energy-total"]').text()).toContain('120')
    wrapper.unmount()
  })

  it('says when a device is gone', async () => {
    signedIn('Admin', 'en')
    api.getDevice.mockResolvedValue({
      data: undefined,
      error: { status: 404, code: 'devices.not_found' },
      response: new Response(null, { status: 404 }),
    })
    const { wrapper } = await open('/devices/nope')
    expect(wrapper.find('h1').text()).toBe('Device not found')
    wrapper.unmount()
  })
})
