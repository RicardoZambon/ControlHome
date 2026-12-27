import type { NotificationDto, PersonDto } from '@controlhome/api-client'

/** A person as another member of the household sees them. */
export const person = (
  id: string,
  name: string,
  shared = true,
  change: Partial<PersonDto> = {},
): PersonDto => ({
  id,
  name,
  userId: `u-${id}`,
  isMe: false,
  canDecide: false,
  tracked: shared,
  shared,
  state: shared ? 'home' : null,
  setByHand: false,
  unconfirmed: false,
  stateSinceUtc: shared ? '2026-10-12T10:00:00Z' : null,
  awayAfterMinutes: 10,
  endpointIds: null,
  ...change,
})

export const notification = (id: string, change: Partial<NotificationDto> = {}): NotificationDto => ({
  id,
  automationId: 'a1',
  title: 'Washer finished',
  message: 'The washer has finished.',
  code: null,
  createdAtUtc: '2026-10-12T10:00:00Z',
  lastAtUtc: '2026-10-12T10:00:00Z',
  count: 1,
  readAtUtc: null,
  ...change,
})
