<script setup lang="ts">
import {
  releasePersonDevices,
  setPersonSharing,
  setPersonState,
  type PersonDto,
  type PresenceState,
} from '@controlhome/api-client'
import { Badge, Button, Label, Switch, ToggleGroup, ToggleGroupItem } from '@controlhome/ui'
import { House, LogOut, Pencil, Trash2 } from '@lucide/vue'
import { computed, ref, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import UserAvatar from '../../../components/UserAvatar.vue'
import { useProblem } from '../../../composables/useProblem'
import { formatClock } from '../../../lib/format'
import { unwrap } from '../../../lib/problem'

/**
 * One person: where they are, and what they decide about it. An Admin sees the switches of somebody with an account too,
 * but can only switch them off.
 */
const props = defineProps<{ person: PersonDto; isAdmin: boolean; now: Date; timeZone?: string }>()
const emit = defineEmits<{ saved: [person: PersonDto]; edit: []; delete: [] }>()
const { t, locale } = useI18n()
const problem = useProblem()
const id = useId()
const busy = ref(false)

const status = computed(() => {
  const { state, stateSinceUtc } = props.person
  if (state === null) return t('people.state.private')
  if (state === 'unknown' || !stateSinceUtc) return t(`people.state.${state}`)
  return t('people.since', {
    state: t(`people.state.${state}`),
    time: formatClock(stateSinceUtc, props.now, locale.value, props.timeZone),
  })
})
const showSwitches = computed(() => props.person.canDecide || props.isAdmin)

async function send(request: () => Promise<PersonDto>): Promise<void> {
  busy.value = true
  try {
    emit('saved', await request())
  } catch (error) {
    problem.toastError(error)
  } finally {
    busy.value = false
  }
}
function setState(value: unknown): void {
  // Pressing the chosen one again keeps it, but now by hand.
  const state = (typeof value === 'string' && value ? value : props.person.state) as PresenceState
  void send(async () => unwrap(await setPersonState({ path: { id: props.person.id }, body: { state } })))
}
function release(): void {
  void send(async () => unwrap(await releasePersonDevices({ path: { id: props.person.id } })))
}
function setSharing(change: { tracked?: boolean; shared?: boolean }): void {
  const { tracked, shared } = { ...props.person, ...change }
  void send(async () =>
    unwrap(await setPersonSharing({ path: { id: props.person.id }, body: { tracked, shared } })),
  )
}
</script>

<template>
  <li class="grid content-start gap-4 rounded-xl border bg-card p-4 shadow-xs sm:p-5" data-slot="person">
    <div class="flex items-start gap-3">
      <UserAvatar :name="person.name" :seed="person.id" />
      <div class="grid min-w-0 flex-1 gap-0.5">
        <h2 class="truncate font-medium">
          {{ person.name }}
          <span v-if="person.isMe" class="font-normal text-muted-foreground">{{ t('people.you') }}</span>
        </h2>
        <p class="text-sm text-muted-foreground" data-slot="person-state">{{ status }}</p>
        <p v-if="person.setByHand || person.unconfirmed" class="flex flex-wrap gap-1.5 pt-1">
          <Badge v-if="person.setByHand" variant="secondary">{{ t('people.byHand') }}</Badge>
          <Badge v-if="person.unconfirmed" variant="outline">{{ t('people.unconfirmed') }}</Badge>
        </p>
      </div>
      <div v-if="isAdmin" class="flex shrink-0">
        <Button
          variant="ghost"
          size="icon"
          :aria-label="t('people.edit', { name: person.name })"
          @click="emit('edit')"
        >
          <Pencil />
        </Button>
        <Button
          variant="ghost"
          size="icon"
          :aria-label="t('people.remove', { name: person.name })"
          @click="emit('delete')"
        >
          <Trash2 />
        </Button>
      </div>
    </div>

    <ToggleGroup
      v-if="person.canDecide"
      type="single"
      variant="outline"
      :model-value="person.state ?? undefined"
      :disabled="busy"
      :aria-label="t('people.whereIs', { name: person.name })"
      @update:model-value="setState"
    >
      <ToggleGroupItem value="home">
        <House aria-hidden="true" />
        {{ t('people.state.home') }}
      </ToggleGroupItem>
      <ToggleGroupItem value="away">
        <LogOut aria-hidden="true" />
        {{ t('people.state.away') }}
      </ToggleGroupItem>
    </ToggleGroup>

    <div v-if="showSwitches" class="grid gap-3 border-t pt-4">
      <div v-for="key in ['shared', 'tracked'] as const" :key="key" class="flex items-start gap-3">
        <Switch
          :id="`${id}-${key}`"
          class="mt-0.5"
          :model-value="person[key]"
          :disabled="busy || (!person.canDecide && !person[key])"
          :aria-describedby="`${id}-${key}-help`"
          @update:model-value="(value: boolean) => setSharing({ [key]: value })"
        />
        <div class="grid gap-0.5">
          <Label :for="`${id}-${key}`">{{ t(`people.${key}.label`) }}</Label>
          <p :id="`${id}-${key}-help`" class="text-sm text-muted-foreground">
            {{
              key === 'shared' && !person.userId
                ? t('people.shared.helpNoAccount')
                : t(`people.${key}.help`, { minutes: person.awayAfterMinutes })
            }}
          </p>
        </div>
      </div>
      <div v-if="person.canDecide && person.endpointIds?.length" class="grid justify-items-start gap-1.5">
        <Button variant="outline" size="sm" :disabled="busy" @click="release">
          {{ t('people.release.label') }}
        </Button>
        <p class="text-sm text-muted-foreground">{{ t('people.release.help') }}</p>
      </div>
      <p v-if="!person.canDecide" class="text-sm text-muted-foreground">
        {{ t('people.onlyThey', { name: person.name }) }}
      </p>
    </div>
  </li>
</template>
