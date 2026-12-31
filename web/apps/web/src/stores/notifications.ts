import {
  deleteNotification,
  deleteReadNotifications,
  listNotifications,
  readNotifications,
  type NotificationDto,
} from '@controlhome/api-client'
import { defineStore } from 'pinia'
import { computed, shallowRef } from 'vue'
import { unwrap } from '../lib/problem'

/** The signed-in person's notifications, newest first: the bell counts them and the page lists them. */
export const useNotificationsStore = defineStore('notifications', () => {
  const items = shallowRef<readonly NotificationDto[]>([])
  const loaded = shallowRef(false)
  const unread = computed(() => items.value.filter((entry) => entry.readAtUtc === null))

  let pending: Promise<void> | undefined
  /** Something changed after the request was sent, so its answer may be old: ask again. */
  let again = false
  /** Goes up when somebody signs out: an answer for the person before is dropped. */
  let owner = 0

  async function fetchAll(): Promise<void> {
    const current = owner
    let list: NotificationDto[]
    do {
      again = false
      list = unwrap(await listNotifications())
      if (current !== owner) return
    } while (again)
    items.value = list
    loaded.value = true
  }

  function load(): Promise<void> {
    if (pending) {
      again = true
      return pending
    }
    const request = fetchAll().finally(() => {
      if (pending === request) pending = undefined
    })
    pending = request
    return request
  }

  /** One that just came: a new entry, or an older one that came again. */
  function receive(notification: NotificationDto): void {
    if (pending) again = true
    items.value = [notification, ...items.value.filter((entry) => entry.id !== notification.id)]
  }

  async function markRead(ids: readonly string[]): Promise<void> {
    if (ids.length === 0) return
    unwrap(await readNotifications({ body: { ids: [...ids] } }))
    await load()
  }

  async function remove(id: string): Promise<void> {
    unwrap(await deleteNotification({ path: { id } }))
    await load()
  }

  async function removeRead(ids: readonly string[]): Promise<void> {
    unwrap(await deleteReadNotifications({ body: { ids: [...ids] } }))
    await load()
  }

  function reset(): void {
    owner += 1
    again = false
    pending = undefined
    items.value = []
    loaded.value = false
  }

  return { items, loaded, unread, load, receive, markRead, remove, removeRead, reset }
})
