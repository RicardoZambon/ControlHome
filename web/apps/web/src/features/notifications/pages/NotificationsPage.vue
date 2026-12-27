<script setup lang="ts">
import type { NotificationDto } from '@controlhome/api-client'
import { Alert, AlertDescription, Badge, Button, Skeleton, cn } from '@controlhome/ui'
import { Bell, CheckCheck, CircleAlert, RefreshCw, Trash2, X } from '@lucide/vue'
import { computed, onMounted, ref, shallowRef } from 'vue'
import { useI18n } from 'vue-i18n'
import PageHeader from '../../../components/PageHeader.vue'
import { useNotificationText } from '../../../composables/useNotificationText'
import { useProblem } from '../../../composables/useProblem'
import { formatClock } from '../../../lib/format'
import { useServerNow } from '../../../lib/serverClock'
import { useHomeStore } from '../../../stores/home'
import { useNotificationsStore } from '../../../stores/notifications'

/**
 * The person's own notifications. Opening the page reads the ones that are there; they keep their "new" mark until the
 * page is left. One that comes while the page is open stays unread.
 */
const { t, locale } = useI18n()
const store = useNotificationsStore()
const homes = useHomeStore()
const problem = useProblem()
const text = useNotificationText()
const now = useServerNow(60_000)

const loading = ref(!store.loaded)
const loadError = shallowRef<unknown>(null)
const fresh = ref(new Set<string>())
const isNew = (entry: NotificationDto) => entry.readAtUtc === null || fresh.value.has(entry.id)
/** Read before the page was opened: the ones it still marks as new stay. */
const read = computed(() => store.items.filter((entry) => !isNew(entry)).map((entry) => entry.id))

async function readAll(): Promise<void> {
  const ids = store.unread.map((entry) => entry.id)
  for (const id of ids) fresh.value.add(id)
  await store.markRead(ids)
}

async function load(): Promise<void> {
  loadError.value = null
  loading.value = !store.loaded
  try {
    await store.load()
    await readAll()
  } catch (error) {
    loadError.value = error
  } finally {
    loading.value = false
  }
}
onMounted(load)

const busy = ref(false)
async function change(action: () => Promise<void>): Promise<void> {
  busy.value = true
  try {
    await action()
  } catch (error) {
    problem.toastError(error)
  } finally {
    busy.value = false
  }
}
const time = (value: string) => formatClock(value, now.value, locale.value, homes.home?.timeZoneId)
</script>

<template>
  <div>
    <PageHeader
      :eyebrow="t('notifications.eyebrow')"
      :title="t('notifications.title')"
      :description="t('notifications.description')"
    >
      <template #actions>
        <Button v-if="store.unread.length > 0" variant="outline" :disabled="busy" @click="change(readAll)">
          <CheckCheck />
          {{ t('notifications.readAll') }}
        </Button>
        <Button
          v-if="read.length > 0"
          variant="outline"
          :disabled="busy"
          @click="change(() => store.removeRead(read))"
        >
          <Trash2 />
          {{ t('notifications.deleteRead') }}
        </Button>
      </template>
    </PageHeader>

    <Alert v-if="loadError" variant="destructive" class="mb-4">
      <AlertDescription class="flex flex-wrap items-center justify-between gap-3">
        {{ problem.message(loadError) }}
        <Button variant="outline" size="sm" @click="load">
          <RefreshCw />
          {{ t('common.retry') }}
        </Button>
      </AlertDescription>
    </Alert>

    <div v-if="loading" class="grid gap-3" role="status" :aria-label="t('common.loading')">
      <Skeleton v-for="index in 3" :key="index" class="h-20 w-full rounded-xl" />
    </div>
    <p
      v-else-if="store.items.length === 0 && !loadError"
      class="rounded-xl border bg-card p-6 text-muted-foreground"
    >
      {{ t('notifications.empty') }}
    </p>
    <ul
      v-else-if="store.items.length > 0"
      class="divide-y rounded-xl border bg-card shadow-xs"
      :aria-label="t('notifications.title')"
    >
      <li
        v-for="entry in store.items"
        :key="entry.id"
        class="flex items-start gap-3 p-4 sm:gap-4 sm:p-5"
        data-slot="notification"
      >
        <component
          :is="entry.code?.startsWith('automations.') ? CircleAlert : Bell"
          :class="
            cn(
              'mt-0.5 size-5 shrink-0',
              entry.code?.startsWith('automations.')
                ? 'text-destructive'
                : isNew(entry)
                  ? 'text-primary'
                  : 'text-muted-foreground',
            )
          "
          aria-hidden="true"
        />
        <div class="grid min-w-0 flex-1 gap-1">
          <h2 class="flex flex-wrap items-center gap-2 text-sm font-medium">
            <span class="min-w-0 break-words">{{ entry.title }}</span>
            <Badge v-if="isNew(entry)">{{ t('notifications.new') }}</Badge>
            <Badge v-if="entry.count > 1" variant="secondary">
              {{ t('notifications.times', { n: entry.count }) }}
            </Badge>
          </h2>
          <p class="text-sm break-words whitespace-pre-line">{{ text(entry) }}</p>
          <time :datetime="entry.lastAtUtc" class="text-xs text-muted-foreground tabular-nums">
            {{ time(entry.lastAtUtc) }}
          </time>
        </div>
        <Button
          variant="ghost"
          size="icon"
          :disabled="busy"
          :aria-label="t('notifications.delete', { name: entry.title })"
          @click="change(() => store.remove(entry.id))"
        >
          <X />
        </Button>
      </li>
    </ul>
  </div>
</template>
