<script setup lang="ts">
import {
  createScene,
  deleteScene,
  getScene,
  updateScene,
  type SceneCommand,
  type SceneDto,
} from '@controlhome/api-client'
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
  Input,
  Label,
  Skeleton,
  toast,
} from '@controlhome/ui'
import { Plus, RefreshCw, Save, Trash, Zap } from '@lucide/vue'
import { computed, onMounted, ref, shallowRef, useId } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import FormAlert from '../../../components/FormAlert.vue'
import PageHeader from '../../../components/PageHeader.vue'
import { usePageTrail } from '../../../composables/usePageTrail'
import { useProblem } from '../../../composables/useProblem'
import { useStepUp } from '../../../composables/useStepUp'
import { fieldErrorsOf, unwrap } from '../../../lib/problem'
import {
  MAX_ACTIONS,
  NAME_MAX,
  commandErrors,
  isCritical,
  item,
  newCommand,
  toDraftErrors,
  type DraftErrors,
  type Item,
} from '../builder'
import CommandFields from '../components/CommandFields.vue'
import EntryCard from '../components/EntryCard.vue'
import LeaveGuard from '../components/LeaveGuard.vue'
import SafetyNotice from '../components/SafetyNotice.vue'
import { provideAutomationContext } from '../context'

/** A scene: a name and the commands it sends together. */
const { t } = useI18n()
const route = useRoute()
const router = useRouter()
const problem = useProblem()
const withStepUp = useStepUp()
const { home, describe } = provideAutomationContext()
const id = useId()

const sceneId = computed(() => (route.name === 'scene' ? String(route.params.id) : null))
const scene = shallowRef<SceneDto | null>(null)
const name = ref('')
const commands = ref<Item<SceneCommand>[]>([item(newCommand())])
const allowSafetyCritical = ref(false)
const loading = ref(true)
const loadError = shallowRef<unknown>(null)
const errors = ref<DraftErrors>({})
const saveError = ref('')
const saving = ref(false)

const snapshot = () =>
  JSON.stringify([name.value.trim(), commands.value.map((entry) => entry.value), allowSafetyCritical.value])
const saved = ref(snapshot())
const dirty = computed(() => !loading.value && snapshot() !== saved.value)

usePageTrail(() => [
  { label: t('automations.title'), to: { name: 'automations', query: { tab: 'scenes' } } },
  { label: scene.value?.name ?? (sceneId.value ? t('automations.scenes.one') : t('automations.scenes.new')) },
])

async function load(): Promise<void> {
  loading.value = true
  loadError.value = null
  try {
    const [, loaded] = await Promise.all([
      home.load(),
      sceneId.value ? getScene({ path: { id: sceneId.value } }).then(unwrap) : null,
    ])
    if (loaded) {
      scene.value = loaded
      name.value = loaded.name
      commands.value = loaded.commands.map((command) => item(command))
      allowSafetyCritical.value = loaded.allowSafetyCritical
      errors.value = toDraftErrors(loaded.problems.map(({ path, code }) => [path, code] as const))
      saved.value = snapshot()
    }
  } catch (error) {
    loadError.value = error
  } finally {
    loading.value = false
  }
}
onMounted(load)

const critical = computed(() => commands.value.some((entry) => isCritical(home.facts.value, entry.value)))

function check(): DraftErrors {
  const found: DraftErrors = {}
  if (!name.value.trim()) found.name = ['automations.required']
  if (commands.value.length === 0) found.commands = ['automations.required']
  commands.value.forEach((entry, index) => {
    const codes = [...new Set(commandErrors(home.facts.value, entry.value).filter((code) => !!code))]
    if (codes.length > 0) found[`commands[${index}]`] = codes as string[]
  })
  if (critical.value && !allowSafetyCritical.value)
    found.allowSafetyCritical = ['automations.safety_permission_required']
  return found
}

function remove(index: number): void {
  commands.value.splice(index, 1)
  errors.value = {}
}

async function save(): Promise<void> {
  saveError.value = ''
  errors.value = check()
  if (Object.keys(errors.value).length > 0) {
    saveError.value = t('errors.validation.failed')
    return
  }
  saving.value = true
  try {
    const current = scene.value
    const body = {
      name: name.value.trim(),
      commands: commands.value.map((entry) => entry.value),
      allowSafetyCritical: allowSafetyCritical.value,
      version: current?.version ?? null,
    }
    const result = await withStepUp(
      async () =>
        unwrap(await (current ? updateScene({ path: { id: current.id }, body }) : createScene({ body }))),
      { title: t('automations.safety.prompt', { name: body.name }) },
    )
    if (!result) return
    saved.value = snapshot()
    toast.success(t('automations.toast.saved', { name: result.name }))
    await router.push({ name: 'automations', query: { tab: 'scenes' } })
  } catch (error) {
    const fields = fieldErrorsOf(error)
    if (fields)
      errors.value = toDraftErrors(
        Object.entries(fields).flatMap(([path, codes]) => codes.map((code) => [path, code] as const)),
      )
    saveError.value = problem.message(error)
  } finally {
    saving.value = false
  }
}

const deleteOpen = ref(false)
const deleting = ref(false)
const deleteError = ref('')
async function confirmDelete(): Promise<void> {
  if (!scene.value) return
  deleting.value = true
  deleteError.value = ''
  try {
    unwrap(await deleteScene({ path: { id: scene.value.id } }))
    saved.value = snapshot()
    toast.success(t('automations.toast.deleted', { name: scene.value.name }))
    await router.push({ name: 'automations', query: { tab: 'scenes' } })
  } catch (error) {
    deleteError.value = problem.message(error)
  } finally {
    deleting.value = false
  }
}
</script>

<template>
  <div>
    <PageHeader
      :eyebrow="t('automations.scenes.title')"
      :title="scene?.name ?? (sceneId ? t('automations.scenes.one') : t('automations.scenes.new'))"
      :description="t('automations.scenes.description')"
    >
      <template v-if="scene" #actions>
        <Button variant="ghost" size="icon" :aria-label="t('common.delete')" @click="deleteOpen = true">
          <Trash />
        </Button>
      </template>
    </PageHeader>

    <Alert v-if="loadError && !loading" variant="destructive">
      <AlertDescription class="flex flex-wrap items-center justify-between gap-3">
        {{ problem.message(loadError) }}
        <Button variant="outline" size="sm" @click="load">
          <RefreshCw />
          {{ t('common.retry') }}
        </Button>
      </AlertDescription>
    </Alert>

    <Skeleton
      v-else-if="loading"
      class="h-48 w-full max-w-3xl rounded-xl"
      :aria-label="t('common.loading')"
    />

    <form v-else class="grid max-w-3xl gap-8" novalidate :inert="saving || undefined" @submit.prevent="save">
      <div class="grid gap-2">
        <Label :for="`${id}-name`">{{ t('automations.fields.name') }}</Label>
        <Input
          :id="`${id}-name`"
          v-model="name"
          :maxlength="NAME_MAX"
          autocomplete="off"
          :aria-invalid="errors.name ? 'true' : undefined"
          :aria-describedby="errors.name ? `${id}-name-error` : undefined"
        />
        <p v-if="errors.name" :id="`${id}-name-error`" class="text-sm text-destructive" role="alert">
          {{ describe.error(errors.name[0]!) }}
        </p>
      </div>

      <section class="grid gap-4">
        <h2 class="font-serif text-xl font-medium">{{ t('automations.scenes.commands') }}</h2>
        <ul v-if="commands.length > 0" class="grid gap-3">
          <EntryCard
            v-for="(entry, index) in commands"
            :key="entry.key"
            :title="t('automations.steps.command')"
            :icon="Zap"
            :errors="errors[`commands[${index}]`]"
            @remove="remove(index)"
          >
            <CommandFields v-model="entry.value" />
          </EntryCard>
        </ul>
        <p v-else-if="errors.commands" class="text-sm text-destructive" role="alert">
          {{ t('automations.needAction') }}
        </p>
        <Button
          type="button"
          variant="outline"
          size="sm"
          class="justify-self-start"
          :disabled="commands.length >= MAX_ACTIONS"
          @click="commands.push(item(newCommand()))"
        >
          <Plus />
          {{ t('automations.add.command') }}
        </Button>
      </section>

      <SafetyNotice
        v-if="critical"
        v-model="allowSafetyCritical"
        :description="t('automations.safety.scene')"
        :errors="errors.allowSafetyCritical"
      />
      <FormAlert v-if="saveError" :message="saveError" />
      <Button type="submit" :loading="saving" class="justify-self-start max-sm:w-full">
        <Save />
        {{ scene ? t('common.save') : t('automations.scenes.create') }}
      </Button>
    </form>

    <AlertDialog :open="deleteOpen" @update:open="(open) => (deleteOpen = open || deleting)">
      <AlertDialogContent v-if="scene">
        <AlertDialogHeader>
          <AlertDialogTitle class="font-serif text-2xl font-medium tracking-tight">
            {{ t('automations.delete.title', { name: scene.name }) }}
          </AlertDialogTitle>
          <AlertDialogDescription>{{ t('automations.scenes.deleteDescription') }}</AlertDialogDescription>
        </AlertDialogHeader>
        <FormAlert v-if="deleteError" :message="deleteError" />
        <AlertDialogFooter>
          <AlertDialogCancel :disabled="deleting">{{ t('common.cancel') }}</AlertDialogCancel>
          <Button variant="destructive" :loading="deleting" @click="confirmDelete">
            {{ t('common.delete') }}
          </Button>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>

    <LeaveGuard :dirty="dirty" />
  </div>
</template>
