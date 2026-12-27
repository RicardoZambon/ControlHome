<script setup lang="ts">
import {
  AlertDialog,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
  Button,
} from '@controlhome/ui'
import { useEventListener } from '@vueuse/core'
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { onBeforeRouteLeave } from 'vue-router'
import { useSessionStore } from '../../../stores/session'

/** Asks before an Admin leaves a page with unsaved changes. */
const props = defineProps<{ dirty: boolean }>()
const { t } = useI18n()
const session = useSessionStore()

const open = ref(false)
let leave: ((go: boolean) => void) | undefined
function answer(go: boolean): void {
  open.value = false
  leave?.(go)
  leave = undefined
}
onBeforeRouteLeave((to) => {
  // The session ended: the sign-in page must open (the form cannot be saved anyway).
  if (!session.isAdmin || !props.dirty || to.name === 'login') return true
  open.value = true
  return new Promise<boolean>((resolve) => {
    leave?.(false)
    leave = resolve
  })
})
useEventListener(window, 'beforeunload', (event: BeforeUnloadEvent) => {
  if (session.isAdmin && props.dirty) event.preventDefault()
})
</script>

<template>
  <AlertDialog :open="open" @update:open="(value) => !value && answer(false)">
    <AlertDialogContent>
      <AlertDialogHeader>
        <AlertDialogTitle class="font-serif text-2xl font-medium tracking-tight">
          {{ t('automations.leave.title') }}
        </AlertDialogTitle>
        <AlertDialogDescription>{{ t('automations.leave.description') }}</AlertDialogDescription>
      </AlertDialogHeader>
      <AlertDialogFooter>
        <AlertDialogCancel>{{ t('automations.leave.stay') }}</AlertDialogCancel>
        <Button variant="destructive" @click="answer(true)">{{ t('automations.leave.go') }}</Button>
      </AlertDialogFooter>
    </AlertDialogContent>
  </AlertDialog>
</template>
