import type { APIRequestContext } from '@playwright/test'
import {
  SIMULATED,
  advanceClock,
  attributeValue,
  completeSetup,
  createSimulatedHome,
  expect,
  resetApp,
  sendCommand,
  test,
  waitForLive,
} from './fixtures'
import { t } from './i18n'

// Milestone 3.1: an automation built in the browser from the sunset template runs when the sun sets. The spec does not
// wait for the evening: it moves the server's clock to just after the next run the server announced.

/** The parts of `GET /api/automations` the spec uses. */
interface Automation {
  id: string
  name: string
  nextRunAtUtc: string | null
  lastRun: { status: string } | null
}

async function onlyAutomation(request: APIRequestContext): Promise<Automation> {
  const response = await request.get('/api/automations')
  expect(response.status(), await response.text()).toBe(200)
  const list = (await response.json()) as Automation[]
  expect(list).toHaveLength(1)
  return list[0]!
}

/** The server's clock (moved forward by earlier specs), without moving it. */
async function serverNow(request: APIRequestContext): Promise<number> {
  return Date.parse(await advanceClock(request, 0))
}

const lightIsOn = (request: APIRequestContext) => attributeValue(request, SIMULATED.light, 'switch', 'on')

test.beforeEach(async ({ page, request }) => {
  await resetApp(request)
  // A place far from any home, only to have a sunset every day.
  await completeSetup(page.request, { latitude: -10, longitude: -50 })
})

test('turns on the light at sunset and shows the run', async ({ page, gates }) => {
  const home = await createSimulatedHome(page.request)
  await sendCommand(page.request, home.light, 'switch', 'turnOff')
  await expect.poll(() => lightIsOn(page.request)).toBe(false)

  await page.goto('/automations')
  await waitForLive(page)
  await expect(page.getByText(t('automations.empty'))).toBeVisible()
  await gates.check('automations, empty')

  // Build it: the template already found the light.
  await page.getByRole('link', { name: t('automations.new') }).click()
  await page.getByRole('button', { name: t('automations.templates.sunset-lights.name') }).click()
  await expect(page.getByLabel(t('automations.fields.name'), { exact: true })).toHaveValue(
    t('automations.templates.sunset-lights.name'),
  )
  await expect(page.locator('[data-slot="actions"] [data-slot="entry"]')).toContainText(SIMULATED.light)
  await gates.check('automation builder with the sunset template')
  await page.getByRole('button', { name: t('automations.create') }).click()
  await expect(page).toHaveURL(/\/automations\/[0-9a-f-]{36}$/)
  await expect(page.getByText(t('automations.runs.empty'))).toBeVisible()

  // One minute before sunset nothing happens.
  const { nextRunAtUtc } = await onlyAutomation(page.request)
  const untilSunset = Math.floor((Date.parse(nextRunAtUtc!) - (await serverNow(page.request))) / 1000)
  expect(untilSunset).toBeGreaterThan(0)
  expect(untilSunset).toBeLessThanOrEqual(25 * 60 * 60)
  if (untilSunset > 120) {
    await advanceClock(page.request, untilSunset - 60)
    expect((await onlyAutomation(page.request)).lastRun).toBeNull()
    expect(await lightIsOn(page.request)).toBe(false)
  }

  // Sunset: the light goes on, and the open page shows the run without a reload.
  const left = Math.ceil((Date.parse(nextRunAtUtc!) - (await serverNow(page.request))) / 1000)
  await advanceClock(page.request, Math.max(left, 0) + 1)
  await expect.poll(() => lightIsOn(page.request), { timeout: 15_000 }).toBe(true)
  const run = page.locator('[data-slot="run"]')
  await expect(run).toHaveCount(1)
  await expect(run.locator('[data-slot="run-status"]')).toHaveAttribute('data-status', 'completed')
  await run.locator('summary').click()
  await expect(run.locator('[data-slot="step"]')).toContainText(SIMULATED.light)
  await gates.check('automation with a run')

  // The next one is tomorrow's sunset, and the list tells how the last one went.
  const after = await onlyAutomation(page.request)
  expect(Date.parse(after.nextRunAtUtc!) - Date.parse(nextRunAtUtc!)).toBeGreaterThan(23 * 60 * 60 * 1000)
  await page.goto('/automations')
  await expect(page.locator('[data-slot="automation"]')).toContainText(t('automations.status.completed'))
})

// Started by hand: what is checked is the message on the open page.
test('shows the message of an automation on the open page', async ({ page }) => {
  await createSimulatedHome(page.request)
  await page.goto('/automations/new?template=door-left-open')
  await waitForLive(page)
  const trigger = page.locator('[data-slot="triggers"] [data-slot="entry"]')
  await expect(trigger).toContainText(SIMULATED.contact)
  await page.getByRole('button', { name: t('automations.create') }).click()
  await expect(page).toHaveURL(/\/automations\/[0-9a-f-]{36}$/)
  await page.getByRole('button', { name: t('automations.run') }).click()
  await expect(page.getByText(t('automations.templates.door-left-open.message')).first()).toBeVisible()
})
