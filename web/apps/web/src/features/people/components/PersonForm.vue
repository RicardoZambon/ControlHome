<script setup lang="ts">
import { createPerson, updatePerson, type PersonDto, type UserDto } from '@controlhome/api-client'
import {
  Button,
  Checkbox,
  DialogClose,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
  Input,
  Label,
} from '@controlhome/ui'
import { computed, ref, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import FormAlert from '../../../components/FormAlert.vue'
import SearchableSelect from '../../../components/SearchableSelect.vue'
import { useProblem } from '../../../composables/useProblem'
import { useStepUp } from '../../../composables/useStepUp'
import { fieldErrorsOf, unwrap } from '../../../lib/problem'
import { fullEndpointName, useDevicesStore } from '../../../stores/devices'

/** An Admin adds a person (`person` = null) or changes their name, devices and waiting time. */
const props = defineProps<{
  person: PersonDto | null
  people: readonly PersonDto[]
  users: readonly UserDto[]
}>()
const emit = defineEmits<{ saved: [person: PersonDto] }>()
const { t, te } = useI18n()
const problem = useProblem()
const withStepUp = useStepUp()
const devices = useDevicesStore()
const id = useId()

const NAME_MAX = 100
const NO_ACCOUNT = 'none'
const name = ref(props.person?.name ?? '')
const account = ref(NO_ACCOUNT)
const minutes = ref<number | string>(props.person?.awayAfterMinutes ?? 10)
const chosen = ref(new Set(props.person?.endpointIds ?? []))
const error = ref('')
const saving = ref(false)

const accounts = computed(() => {
  const used = new Set(props.people.map((entry) => entry.userId))
  return [
    { value: NO_ACCOUNT, label: t('people.form.noAccount') },
    ...props.users
      .filter((user) => !used.has(user.id))
      .map((user) => ({ value: user.id, label: user.displayName, hint: user.userName })),
  ]
})
/** What can say whether somebody is here, and belongs to nobody else. */
const trackers = computed(() => {
  const taken = new Set(
    props.people.filter((entry) => entry.id !== props.person?.id).flatMap((entry) => entry.endpointIds ?? []),
  )
  return devices.endpointEntries
    .filter(
      ({ endpoint }) =>
        !taken.has(endpoint.id) &&
        endpoint.capabilities.some((entry) => entry.capabilityId === 'presence' && !entry.retired),
    )
    .map(({ device, endpoint }) => ({ id: endpoint.id, name: fullEndpointName(device, endpoint) }))
})

function toggle(endpointId: string, on: boolean): void {
  if (on) chosen.value.add(endpointId)
  else chosen.value.delete(endpointId)
}
function chooseAccount(value: string): void {
  account.value = value
  if (!name.value) name.value = props.users.find((user) => user.id === value)?.displayName ?? ''
}

async function save(): Promise<void> {
  const wait = Number(minutes.value)
  if (!name.value.trim() || !Number.isInteger(wait) || wait < 1 || wait > 60) {
    error.value = t(name.value.trim() ? 'people.form.minutesInvalid' : 'people.form.nameRequired')
    return
  }
  error.value = ''
  saving.value = true
  const body = { name: name.value.trim(), endpointIds: [...chosen.value], awayAfterMinutes: wait }
  try {
    const saved = await withStepUp(
      async () =>
        unwrap(
          await (props.person
            ? updatePerson({ path: { id: props.person.id }, body })
            : createPerson({
                body: { ...body, userId: account.value === NO_ACCOUNT ? null : account.value },
              })),
        ),
      { title: t('people.form.pin', { name: body.name }) },
    )
    if (saved) emit('saved', saved)
  } catch (failure) {
    const code = Object.values(fieldErrorsOf(failure) ?? {})
      .flat()
      .find((entry) => te(`errors.${entry}`))
    error.value = code ? t(`errors.${code}`) : problem.message(failure)
  } finally {
    saving.value = false
  }
}
</script>

<template>
  <form novalidate class="grid gap-6" @submit.prevent="save">
    <DialogHeader>
      <DialogTitle class="font-serif text-2xl font-medium tracking-tight">
        {{ person ? t('people.edit', { name: person.name }) : t('people.add') }}
      </DialogTitle>
      <DialogDescription>{{ t('people.form.description') }}</DialogDescription>
    </DialogHeader>
    <FormAlert v-if="error" :message="error" />
    <div class="grid gap-5">
      <div v-if="!person" class="grid gap-2">
        <Label :for="`${id}-account`">{{ t('people.form.account') }}</Label>
        <SearchableSelect
          :id="`${id}-account`"
          :model-value="account"
          :options="accounts"
          :label="t('people.form.account')"
          :placeholder="t('schema.choose')"
          :search-placeholder="t('people.form.searchAccount')"
          :empty-text="t('people.form.nothingFound')"
          @update:model-value="chooseAccount"
        />
        <p class="text-sm text-muted-foreground">{{ t('people.form.accountHelp') }}</p>
      </div>
      <div class="grid gap-2">
        <Label :for="`${id}-name`">{{ t('people.form.name') }}</Label>
        <Input :id="`${id}-name`" v-model="name" :maxlength="NAME_MAX" autocomplete="off" />
      </div>
      <fieldset class="grid gap-2">
        <legend class="mb-2 text-sm leading-none font-medium">{{ t('people.form.devices') }}</legend>
        <p class="text-sm text-muted-foreground">
          {{ t(trackers.length > 0 ? 'people.form.devicesHelp' : 'people.form.noDevices') }}
        </p>
        <div v-for="tracker in trackers" :key="tracker.id" class="flex items-center gap-3 py-1">
          <Checkbox
            :id="`${id}-${tracker.id}`"
            :model-value="chosen.has(tracker.id)"
            @update:model-value="(value) => toggle(tracker.id, value === true)"
          />
          <Label :for="`${id}-${tracker.id}`" class="font-normal">{{ tracker.name }}</Label>
        </div>
      </fieldset>
      <div v-if="chosen.size > 0" class="grid gap-2">
        <Label :for="`${id}-minutes`">{{ t('people.form.minutes') }}</Label>
        <Input
          :id="`${id}-minutes`"
          v-model="minutes"
          type="number"
          min="1"
          max="60"
          inputmode="numeric"
          class="w-28 tabular-nums"
        />
        <p class="text-sm text-muted-foreground">{{ t('people.form.minutesHelp') }}</p>
      </div>
    </div>
    <DialogFooter>
      <DialogClose as-child>
        <Button type="button" variant="outline">{{ t('common.cancel') }}</Button>
      </DialogClose>
      <Button type="submit" :loading="saving">{{ t('common.save') }}</Button>
    </DialogFooter>
  </form>
</template>
