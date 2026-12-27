import type { APIRequestContext, Page } from '@playwright/test'
import {
  advanceClock,
  completeSetup,
  createSimulatedPhones,
  createUser,
  expect,
  injectState,
  mutationHeaders,
  resetApp,
  signIn,
  test,
  testData,
  waitForLive,
  type SimulatedDevice,
} from './fixtures'
import { t } from './i18n'

// Milestone 3.2: a person shares where they are, their phone leaves and comes back, an automation follows, and somebody
// who was not looking finds the message later. The phone moves through the test endpoints, the waiting time through the
// server's clock.

const NAME = testData.member.displayName
const card = (page: Page) => page.locator('[data-slot="person"]').filter({ hasText: NAME })
const state = (page: Page) => card(page).locator('[data-slot="person-state"]')
const moves = (request: APIRequestContext, phone: SimulatedDevice, present: boolean) =>
  injectState(request, phone, 'presence', 'present', { kind: 'bool', b: present })

test.beforeEach(async ({ page, request }) => {
  await resetApp(request)
  await completeSetup(page.request)
  await createUser(page.request, testData.member, 'Member')
  await createUser(page.request, testData.viewer, 'Viewer')
})

test('follows a phone, tells the household and keeps the message', async ({ page, browser, gates }) => {
  const [phone] = await createSimulatedPhones(page.request)
  await moves(page.request, phone!, true)

  // The Admin adds the person and their phone; nothing is shared yet.
  await page.goto('/people')
  await waitForLive(page)
  await gates.check('people, empty')
  await page.getByRole('button', { name: t('people.add') }).click()
  await page.getByLabel(t('people.form.account'), { exact: true }).click()
  await page.getByRole('option', { name: NAME }).click()
  await expect(page.getByLabel(t('people.form.name'), { exact: true })).toHaveValue(NAME)
  await page.getByRole('checkbox', { name: phone!.name }).click()
  await gates.check('person form')
  await page.getByRole('button', { name: t('common.save') }).click()
  await expect(state(page)).toHaveText(t('people.state.private'))

  const memberContext = await browser.newContext()
  const viewerContext = await browser.newContext()
  try {
    // The person switches both on, and the Admin's open page follows.
    const own = await memberContext.newPage()
    await signIn(own.request, testData.member)
    await own.goto('/people')
    await waitForLive(own)
    await card(own)
      .getByRole('switch', { name: t('people.shared.label') })
      .click()
    await card(own)
      .getByRole('switch', { name: t('people.tracked.label') })
      .click()
    await expect(state(own)).toContainText(t('people.state.home'))
    await expect(state(page)).toContainText(t('people.state.home'))
    await gates.check('people')

    // "Everybody left" from the template, with a message.
    await page.goto('/automations/new?template=everybody-left')
    await waitForLive(page)
    await page.getByRole('button', { name: t('automations.create') }).click()
    await expect(page).toHaveURL(/\/automations\/[0-9a-f-]{36}$/)

    // A short loss of the connection is no departure.
    await moves(page.request, phone!, false)
    await advanceClock(page.request, 9 * 60)
    await moves(page.request, phone!, true)
    await advanceClock(page.request, 5 * 60)
    await expect(page.getByText(t('automations.runs.empty'))).toBeVisible()
    await expect(state(own)).toContainText(t('people.state.home'))

    // Away for the whole waiting time: the person is away and the automation has set the mode.
    await moves(page.request, phone!, false)
    await advanceClock(page.request, 10 * 60 + 1)
    await expect(state(own)).toContainText(t('people.state.away'))
    await expect(own.locator('[data-slot="mode-picker"] [data-state="on"]')).toHaveText(t('homeMode.away'))
    await expect(page.locator('[data-slot="run-status"]')).toHaveAttribute('data-status', 'completed')
    await gates.check('automation started by a departure')

    // A Viewer sees the mode, but no person.
    const viewer = await viewerContext.newPage()
    await signIn(viewer.request, testData.viewer)
    await viewer.goto('/people')
    await waitForLive(viewer)
    await expect(viewer.getByText(t('people.emptyMember'))).toBeVisible()
    await expect(viewer.getByText(NAME)).toHaveCount(0)

    // Private again: the Admin's page shows it at once.
    await page.goto('/people')
    await expect(state(page)).toContainText(t('people.state.away'))
    await card(own)
      .getByRole('switch', { name: t('people.shared.label') })
      .click()
    await expect(state(page)).toHaveText(t('people.state.private'))
  } finally {
    await memberContext.close()
    await viewerContext.close()
  }
})

test('keeps a message for somebody who was not online', async ({ page, browser, gates }) => {
  const response = await page.request.post('/api/automations', {
    headers: mutationHeaders(),
    data: {
      name: 'Reminder',
      enabled: true,
      allowSafetyCritical: false,
      version: null,
      definition: {
        triggers: [{ type: 'time', at: '03:00', weekdays: null }],
        condition: null,
        actions: [{ type: 'notify', message: 'Take the bins out' }],
        mode: 'single',
      },
    },
  })
  expect(response.status(), await response.text()).toBe(201)
  const { id } = (await response.json()) as { id: string }
  await page.goto(`/automations/${id}`)
  await waitForLive(page)
  for (let run = 1; run <= 2; run += 1) {
    await page.getByRole('button', { name: t('automations.run') }).click()
    await expect(page.locator('[data-slot="run"]')).toHaveCount(run)
  }

  const viewerContext = await browser.newContext()
  try {
    const viewer = await viewerContext.newPage()
    await signIn(viewer.request, testData.viewer)
    await viewer.goto('/devices')
    await viewer.locator('header a[href="/notifications"]').click()
    await expect(viewer).toHaveURL(/\/notifications$/)
    const entry = viewer.locator('[data-slot="notification"]')
    await expect(entry).toHaveCount(1)
    await expect(entry).toContainText('Take the bins out')
    await expect(entry).toContainText(t('notifications.times', { n: 2 }))
    // Read by looking at it; the Admin's own copy stays unread.
    await expect(viewer.locator('[data-slot="unread"]')).toHaveCount(0)
    await viewer.reload()
    await expect(entry).toHaveCount(1)
    await expect(entry.getByText(t('notifications.new'), { exact: true })).toHaveCount(0)
  } finally {
    await viewerContext.close()
  }
  await page.goto('/notifications')
  await expect(
    page.locator('[data-slot="notification"]').getByText(t('notifications.new'), { exact: true }),
  ).toBeVisible()
  await gates.check('notifications')
})
