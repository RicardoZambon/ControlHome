<script setup lang="ts">
import { deletePerson, listPeople, listUsers, type PersonDto, type UserDto } from '@controlhome/api-client'
import {
  Alert,
  AlertDescription,
  AlertDialog,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
  Button,
  Dialog,
  DialogScrollContent,
  Skeleton,
  toast,
} from '@controlhome/ui'
import { RefreshCw, UserRoundPlus } from '@lucide/vue'
import { onMounted, ref, shallowRef, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import FormAlert from '../../../components/FormAlert.vue'
import PageHeader from '../../../components/PageHeader.vue'
import ModePicker from '../../../components/home/ModePicker.vue'
import { useProblem } from '../../../composables/useProblem'
import { unwrap } from '../../../lib/problem'
import { useServerNow } from '../../../lib/serverClock'
import { useDevicesStore } from '../../../stores/devices'
import { useHomeStore } from '../../../stores/home'
import { useRealtimeStore } from '../../../stores/realtime'
import { useSessionStore } from '../../../stores/session'
import PersonCard from '../components/PersonCard.vue'
import PersonForm from '../components/PersonForm.vue'

/** The home's mode and its people: the server sends only who the reader may see. */
const { t } = useI18n()
const session = useSessionStore()
const homes = useHomeStore()
const devices = useDevicesStore()
const realtime = useRealtimeStore()
const problem = useProblem()
const now = useServerNow(60_000)

const people = shallowRef<PersonDto[]>([])
const loading = ref(true)
const loadError = shallowRef<unknown>(null)

let fetches = 0
async function fetchPeople(): Promise<void> {
  const current = ++fetches
  const list = unwrap(await listPeople())
  if (current === fetches) people.value = list
}
async function load(): Promise<void> {
  loading.value = true
  loadError.value = null
  try {
    await fetchPeople()
  } catch (error) {
    loadError.value = error
  } finally {
    loading.value = false
  }
}
onMounted(() => {
  void load()
  void homes.load()
})
watch([() => realtime.peopleVersion, () => realtime.resyncCount], () => {
  // A failed refresh keeps the list; the next change tries again.
  if (!loading.value) fetchPeople().catch(() => undefined)
})

function replace(saved: PersonDto): void {
  // Newer than any list that is still on its way.
  fetches += 1
  const known = people.value.some((entry) => entry.id === saved.id)
  people.value = known
    ? people.value.map((entry) => (entry.id === saved.id ? saved : entry))
    : [...people.value, saved]
}

// --- Admin: add, edit, remove --------------------------------------------------------------------------------------------
const users = shallowRef<UserDto[]>([])
const editing = shallowRef<PersonDto | null>(null)
const formOpen = ref(false)
const formKey = ref(0)

async function openForm(person: PersonDto | null): Promise<void> {
  try {
    const [list] = await Promise.all([listUsers().then(unwrap), devices.load()])
    users.value = list
  } catch (error) {
    problem.toastError(error)
    return
  }
  editing.value = person
  formKey.value += 1
  formOpen.value = true
}
function onSaved(person: PersonDto): void {
  replace(person)
  formOpen.value = false
  toast.success(t('people.toast.saved', { name: person.name }))
}

const removing = shallowRef<PersonDto | null>(null)
const removeOpen = ref(false)
const removeBusy = ref(false)
const removeError = ref('')
function askRemove(person: PersonDto): void {
  removing.value = person
  removeError.value = ''
  removeOpen.value = true
}
async function confirmRemove(): Promise<void> {
  const person = removing.value
  if (!person) return
  removeBusy.value = true
  removeError.value = ''
  try {
    unwrap(await deletePerson({ path: { id: person.id } }))
    fetches += 1
    people.value = people.value.filter((entry) => entry.id !== person.id)
    removeOpen.value = false
    toast.success(t('people.toast.removed', { name: person.name }))
  } catch (error) {
    removeError.value = problem.message(error)
  } finally {
    removeBusy.value = false
  }
}
</script>

<template>
  <div>
    <PageHeader
      :eyebrow="t('people.eyebrow')"
      :title="t('people.title')"
      :description="t('people.description')"
    >
      <template v-if="session.isAdmin" #actions>
        <Button class="max-sm:w-full" @click="openForm(null)">
          <UserRoundPlus />
          {{ t('people.add') }}
        </Button>
      </template>
    </PageHeader>

    <div class="grid gap-8">
      <section class="grid gap-3" aria-labelledby="people-mode">
        <h2 id="people-mode" class="eyebrow">{{ t('homeMode.label') }}</h2>
        <ModePicker />
      </section>

      <Alert v-if="loadError && !loading" variant="destructive">
        <AlertDescription class="flex flex-wrap items-center justify-between gap-3">
          {{ problem.message(loadError) }}
          <Button variant="outline" size="sm" @click="load">
            <RefreshCw />
            {{ t('common.retry') }}
          </Button>
        </AlertDescription>
      </Alert>
      <div
        v-else-if="loading"
        class="grid gap-3 sm:grid-cols-2"
        role="status"
        :aria-label="t('common.loading')"
      >
        <Skeleton v-for="index in 2" :key="index" class="h-48 w-full rounded-xl" />
      </div>
      <p v-else-if="people.length === 0" class="rounded-xl border bg-card p-6 text-muted-foreground">
        {{ session.isAdmin ? t('people.empty') : t('people.emptyMember') }}
      </p>
      <template v-else>
        <ul class="grid gap-3 sm:grid-cols-2" :aria-label="t('people.title')">
          <PersonCard
            v-for="person in people"
            :key="person.id"
            :person="person"
            :is-admin="session.isAdmin"
            :now="now"
            :time-zone="homes.home?.timeZoneId"
            @saved="replace"
            @edit="openForm(person)"
            @delete="askRemove(person)"
          />
        </ul>
        <p class="max-w-2xl text-sm text-muted-foreground">{{ t('people.privacy') }}</p>
      </template>
    </div>

    <Dialog v-model:open="formOpen">
      <DialogScrollContent :close-label="t('common.close')" class="sm:max-w-lg">
        <PersonForm :key="formKey" :person="editing" :people="people" :users="users" @saved="onSaved" />
      </DialogScrollContent>
    </Dialog>

    <AlertDialog v-model:open="removeOpen">
      <AlertDialogContent v-if="removing">
        <AlertDialogHeader>
          <AlertDialogTitle class="font-serif text-2xl font-medium tracking-tight">
            {{ t('people.delete.title', { name: removing.name }) }}
          </AlertDialogTitle>
          <AlertDialogDescription>{{ t('people.delete.description') }}</AlertDialogDescription>
        </AlertDialogHeader>
        <FormAlert v-if="removeError" :message="removeError" />
        <AlertDialogFooter>
          <AlertDialogCancel :disabled="removeBusy">{{ t('common.cancel') }}</AlertDialogCancel>
          <Button variant="destructive" :loading="removeBusy" @click="confirmRemove">
            {{ t('people.delete.confirm') }}
          </Button>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  </div>
</template>
