import type { MeDto, NotificationReceivedDto, PersonDto } from '@controlhome/api-client'
import { flushPromises, type VueWrapper } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import App from '../../../App.vue'
import type { AppLocale } from '../../../i18n'
import { setHubConnectionFactory } from '../../../stores/realtime'
import { mountWithApp } from '../../../test/app'
import { CATALOGUE, basicHome } from '../../../test/devices'
import { notification, person } from '../../../test/people'

// The People page, the mode picker and the notifications in the real app, against a mocked API.

const api = vi.hoisted(() => ({
  getSetupStatus: vi.fn(),
  getMe: vi.fn(),
  getHome: vi.fn(),
  getState: vi.fn(),
  setHomeMode: vi.fn(),
  listDevices: vi.fn(),
  listCapabilities: vi.fn(),
  listRooms: vi.fn(),
  listIntegrations: vi.fn(),
  listUsers: vi.fn(),
  listPeople: vi.fn(),
  createPerson: vi.fn(),
  setPersonSharing: vi.fn(),
  setPersonState: vi.fn(),
  releasePersonDevices: vi.fn(),
  deletePerson: vi.fn(),
  listNotifications: vi.fn(),
  readNotifications: vi.fn(),
  deleteNotification: vi.fn(),
  deleteReadNotifications: vi.fn(),
}))
vi.mock('@controlhome/api-client', async (importOriginal) => ({
  ...(await importOriginal<typeof import('@controlhome/api-client')>()),
  ...api,
}))

const ok = (data?: unknown) => ({ data, error: undefined, response: new Response(null, { status: 200 }) })
const home = {
  id: 1,
  name: 'Casa Azul',
  timeZoneId: 'America/Sao_Paulo',
  latitude: null,
  longitude: null,
  locale: 'en',
  currency: 'BRL',
  pricePerKwh: null,
  mode: 'home',
}
const me = person('p1', 'Ada', true, { isMe: true, canDecide: true, userId: 'u1', endpointIds: ['e-phone'] })

let wrapper: VueWrapper | undefined
let handlers: Map<string, (...args: never[]) => void>
async function hub(method: string, ...args: unknown[]): Promise<void> {
  handlers.get(method)!(...(args as never[]))
  for (let index = 0; index < 3; index += 1) await flushPromises()
}

async function open(path: string, role: 'Admin' | 'Member' | 'Viewer', locale: AppLocale = 'en') {
  const user: MeDto = { id: 'u1', userName: 'ada', displayName: 'Ada', roles: [role], locale, theme: 'light' }
  api.getMe.mockResolvedValue(ok(user))
  const mounted = await mountWithApp(App, { path, locale })
  wrapper = mounted.wrapper
  for (let index = 0; index < 5; index += 1) await flushPromises()
  return mounted.wrapper.find('main')
}
const named = (name: string) =>
  [...document.querySelectorAll<HTMLElement>('button, a')].find(
    (element) => element.getAttribute('aria-label') === name || element.textContent?.trim() === name,
  )

beforeEach(() => {
  vi.resetAllMocks()
  handlers = new Map()
  setHubConnectionFactory(() => ({
    on: (method, handler) => void handlers.set(method, handler),
    onreconnecting: () => undefined,
    onreconnected: () => undefined,
    onclose: () => undefined,
    start: () => Promise.resolve(),
    stop: () => Promise.resolve(),
  }))
  api.getSetupStatus.mockResolvedValue(
    ok({ setupCompleted: true, databaseState: 'Ready', databaseConfigured: true, version: '0.3.0' }),
  )
  api.getHome.mockResolvedValue(ok(home))
  api.getState.mockResolvedValue(ok([]))
  api.listDevices.mockResolvedValue(ok(basicHome()))
  api.listCapabilities.mockResolvedValue(ok(CATALOGUE))
  api.listRooms.mockResolvedValue(ok([]))
  api.listIntegrations.mockResolvedValue(ok([]))
  api.listUsers.mockResolvedValue(ok([]))
  api.listPeople.mockResolvedValue(ok([me, person('p2', 'Bia', false)]))
  api.listNotifications.mockResolvedValue(ok([]))
  api.readNotifications.mockResolvedValue(ok())
  api.deleteNotification.mockResolvedValue(ok())
  api.deleteReadNotifications.mockResolvedValue(ok())
})
afterEach(() => {
  wrapper?.unmount()
  wrapper = undefined
  document.body.innerHTML = ''
})

describe.each(['en', 'pt-BR'] as const)('pages (%s)', (locale) => {
  it.each(['/people', '/notifications'])('shows %s', async (path) => {
    api.listNotifications.mockResolvedValue(
      ok([
        notification('n1', { count: 3 }),
        notification('n2', { title: 'Ada', message: null, code: 'people.devices_changed' }),
        notification('n3', { message: null, code: 'automations.too_many_runs' }),
      ]),
    )
    const main = await open(path, 'Admin', locale)
    expect(main.find('h1').text()).not.toBe('')
    expect(main.find('[role="alert"]').exists()).toBe(false)
  })
})

describe('people', () => {
  it('lets the person decide, and an Admin only switch off', async () => {
    api.listPeople.mockResolvedValue(ok([me, person('p2', 'Bia'), person('p3', 'Caio', false)]))
    const main = await open('/people', 'Admin')
    const [own, shared, hidden] = main.findAll('[data-slot="person"]')
    expect(own!.find('[data-slot="person-state"]').text()).toContain('At home since')
    expect(own!.findAll('[data-slot="toggle-group-item"]')).toHaveLength(2)
    expect(shared!.findAll('[data-slot="toggle-group-item"]')).toHaveLength(0)
    expect(shared!.findAll('[role="switch"]').map((entry) => entry.attributes('disabled'))).toEqual([
      undefined,
      undefined,
    ])
    expect(hidden!.find('[data-slot="person-state"]').text()).toBe('Private')
    expect(
      hidden!.findAll('[role="switch"]').every((entry) => entry.attributes('disabled') !== undefined),
    ).toBe(true)

    api.setPersonSharing.mockResolvedValue(ok({ ...me, shared: false } satisfies PersonDto))
    await own!.find('[role="switch"]').trigger('click')
    await flushPromises()
    expect(api.setPersonSharing).toHaveBeenCalledWith({
      path: { id: 'p1' },
      body: { shared: false, tracked: true },
    })
  })

  it('says who sees somebody without an account', async () => {
    const child = person('p4', 'Davi', false, { userId: null, canDecide: true })
    api.listPeople.mockResolvedValue(ok([me, child]))
    const main = await open('/people', 'Admin')
    const [own, davi] = main.findAll('[data-slot="person"]')
    expect(own!.text()).toContain('Off: only this person does.')
    expect(davi!.text()).toContain('Off: only admins do.')
    expect(davi!.text()).not.toContain('only this person')
    expect(main.text()).toContain('Admins always see somebody without an account.')
    expect(main.text()).toContain('through a second integration')
  })

  it('lets only the person take their devices back', async () => {
    api.releasePersonDevices.mockResolvedValue(ok({ ...me, endpointIds: [] }))
    api.listPeople.mockResolvedValue(ok([me, person('p2', 'Bia', true, { endpointIds: ['e-2'] })]))
    const main = await open('/people', 'Admin')
    const buttons = () => main.findAll('button').filter((entry) => entry.text() === 'Unlink devices')
    expect(buttons()).toHaveLength(1)
    await buttons()[0]!.trigger('click')
    await flushPromises()
    expect(api.releasePersonDevices).toHaveBeenCalledWith({ path: { id: 'p1' } })
    expect(buttons()).toHaveLength(0)
  })

  it('says by hand that somebody is away', async () => {
    api.setPersonState.mockResolvedValue(ok({ ...me, state: 'away', setByHand: true }))
    const main = await open('/people', 'Viewer')
    await main.findAll('[data-slot="person"] [data-slot="toggle-group-item"]')[1]!.trigger('click')
    await flushPromises()
    expect(api.setPersonState).toHaveBeenCalledWith({ path: { id: 'p1' }, body: { state: 'away' } })
    expect(main.find('[data-slot="person"]').text()).toContain('Set by hand')
    expect(main.find('[data-slot="mode-picker"]').exists()).toBe(false)
    expect(main.find('[data-slot="mode"]').text()).toContain('Home')
    expect(named('Add a person')).toBeUndefined()
  })

  it('follows what the server announces', async () => {
    const main = await open('/people', 'Member')
    api.listPeople.mockResolvedValue(ok([me]))
    await hub('PeopleChanged')
    expect(main.findAll('[data-slot="person"]')).toHaveLength(1)
    api.getHome.mockResolvedValue(ok({ ...home, mode: 'night' }))
    await hub('HomeChanged')
    expect(main.find('[data-slot="mode-picker"] [data-state="on"]').text()).toBe('Night')
  })

  it('shows the last mode when two changes come one after the other', async () => {
    const main = await open('/people', 'Member')
    let answer: (value: unknown) => void = () => undefined
    api.getHome.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)))
    await hub('HomeChanged')
    api.getHome.mockResolvedValue(ok({ ...home, mode: 'away' }))
    await hub('HomeChanged')
    answer(ok({ ...home, mode: 'night' }))
    for (let index = 0; index < 3; index += 1) await flushPromises()
    expect(main.find('[data-slot="mode-picker"] [data-state="on"]').text()).toBe('Away')
  })

  it('sets the mode', async () => {
    api.setHomeMode.mockResolvedValue(ok({ ...home, mode: 'away' }))
    const main = await open('/people', 'Member')
    const items = main.findAll('[data-slot="mode-picker"] [data-slot="toggle-group-item"]')
    await items[0]!.trigger('click')
    expect(api.setHomeMode).not.toHaveBeenCalled()
    await items[1]!.trigger('click')
    await flushPromises()
    expect(api.setHomeMode).toHaveBeenCalledWith({ body: { mode: 'away' } })
    expect(items[1]!.attributes('data-state')).toBe('on')
  })
})

describe('notifications', () => {
  const received = (quiet: boolean, count: number): NotificationReceivedDto => ({
    notification: notification('n1', { count }),
    quiet,
  })
  const toasts = () => document.querySelectorAll('[data-sonner-toast]').length

  it('pops up once, counts on the bell and waits there', async () => {
    await open('/people', 'Viewer')
    expect(named('Notifications')).toBeDefined()
    await hub('NotificationReceived', received(false, 1))
    await vi.waitFor(() => expect(toasts()).toBe(1))
    expect(named('Notifications, 1 unread')).toBeDefined()
    await hub('NotificationReceived', received(true, 2))
    expect(toasts()).toBe(1)
    expect(named('Notifications, 1 unread')).toBeDefined()

    // Read in another window.
    api.listNotifications.mockResolvedValue(ok([]))
    await hub('NotificationsChanged')
    expect(named('Notifications')).toBeDefined()
  })

  it('deletes what was read before, not what is still marked as new', async () => {
    const old = notification('n0', { readAtUtc: '2026-10-12T11:00:00Z' })
    api.listNotifications.mockResolvedValue(ok([notification('n1'), old]))
    api.readNotifications.mockImplementation(() => {
      api.listNotifications.mockResolvedValue(
        ok([notification('n1', { readAtUtc: '2026-10-12T12:00:00Z' }), old]),
      )
      return Promise.resolve(ok())
    })
    api.deleteReadNotifications.mockImplementation(() => {
      api.listNotifications.mockResolvedValue(ok([notification('n1', { readAtUtc: '2026-10-12T12:00:00Z' })]))
      return Promise.resolve(ok())
    })
    await open('/notifications', 'Viewer')
    named('Delete read ones')!.click()
    for (let index = 0; index < 3; index += 1) await flushPromises()
    expect(api.deleteReadNotifications).toHaveBeenCalledExactlyOnceWith({ body: { ids: ['n0'] } })
    expect(named('Delete read ones')).toBeUndefined()
  })

  it('reads what the page shows, and only that', async () => {
    api.listNotifications.mockResolvedValue(
      ok([notification('n1'), notification('n0', { readAtUtc: '2026-10-12T11:00:00Z' })]),
    )
    api.readNotifications.mockImplementation(() => {
      api.listNotifications.mockResolvedValue(ok([notification('n1', { readAtUtc: '2026-10-12T12:00:00Z' })]))
      return Promise.resolve(ok())
    })
    const main = await open('/notifications', 'Viewer')
    expect(api.readNotifications).toHaveBeenCalledExactlyOnceWith({ body: { ids: ['n1'] } })
    expect(main.find('[data-slot="notification"]').text()).toContain('New')
    await hub('NotificationReceived', { notification: notification('n2', { title: 'Door' }), quiet: false })
    expect(main.findAll('[data-slot="notification"]')).toHaveLength(2)
    expect(api.readNotifications).toHaveBeenCalledTimes(1)
    expect(named('Notifications, 1 unread')).toBeDefined()
    named('Delete the notification from Door')!.click()
    await flushPromises()
    expect(api.deleteNotification).toHaveBeenCalledWith({ path: { id: 'n2' } })
  })
})
