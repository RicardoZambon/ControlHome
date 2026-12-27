<script setup lang="ts">
import { Button } from '@controlhome/ui'
import { Bell } from '@lucide/vue'
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useNotificationsStore } from '../../stores/notifications'

/** Opens the notifications and shows how many are unread. */
const { t } = useI18n()
const notifications = useNotificationsStore()
const count = computed(() => notifications.unread.length)
</script>

<template>
  <Button as-child variant="ghost" size="icon" class="relative">
    <RouterLink :to="{ name: 'notifications' }" :aria-label="t('notifications.bell', count)">
      <Bell />
      <span
        v-if="count > 0"
        class="absolute top-0.5 right-0.5 flex h-4 min-w-4 items-center justify-center rounded-full bg-primary px-1 text-[0.625rem] leading-none font-medium text-primary-foreground tabular-nums"
        aria-hidden="true"
        data-slot="unread"
      >
        {{ count > 99 ? '99+' : count }}
      </span>
    </RouterLink>
  </Button>
</template>
