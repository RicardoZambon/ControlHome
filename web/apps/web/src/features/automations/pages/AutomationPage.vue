<script setup lang="ts">
import {
  createAutomation,
  deleteAutomation,
  getAutomation,
  listAutomationRuns,
  runAutomation,
  updateAutomation,
  type AutomationDto,
  type AutomationRunDto,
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
  Switch,
  toast,
} from '@controlhome/ui'
import { DoorOpen, Play, RefreshCw, Save, Sunset, Trash, WashingMachine } from '@lucide/vue'
import { useEventListener } from '@vueuse/core'
import { computed, onMounted, ref, shallowRef, useId, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { onBeforeRouteLeave, useRoute, useRouter } from 'vue-router'
import FormAlert from '../../../components/FormAlert.vue'
import PageHeader from '../../../components/PageHeader.vue'
import { usePageTrail } from '../../../composables/usePageTrail'
import { useProblem } from '../../../composables/useProblem'
import { formatDateTime } from '../../../lib/format'
import { fieldErrorsOf, unwrap } from '../../../lib/problem'
import { useSessionStore } from '../../../stores/session'
import {
  MAX_ACTIONS,
  MAX_CONDITIONS,
  MAX_TRIGGERS,
  NAME_MAX,
  draftErrors,
  draftIsCritical,
  emptyDraft,
  item,
  moved,
  newAction,
  newCondition,
  newTrigger,
  toDraft,
  toDraftErrors,
  toRequest,
  type AutomationDraft,
  type DraftErrors,
} from '../builder'
import ActionFields from '../components/ActionFields.vue'
import AddMenu from '../components/AddMenu.vue'
import ChoiceField from '../components/ChoiceField.vue'
import ConditionFields from '../components/ConditionFields.vue'
import EntryCard from '../components/EntryCard.vue'
import RunHistory from '../components/RunHistory.vue'
import SafetyNotice from '../components/SafetyNotice.vue'
import TriggerFields from '../components/TriggerFields.vue'
import { provideAutomationContext } from '../context'
import { ACTION_ICONS, CONDITION_ICONS, TRIGGER_ICONS } from '../icons'
import { TEMPLATES, draftFromTemplate, isTemplate, type TemplateId } from '../templates'
import { onAutomationsChanged, useStepUp } from '../useAutomationHome'

/**
 * One automation: what starts it, what must be true, what it does, and its latest runs. Admins edit it here; everyone else
 * reads it as sentences. A new one starts empty or from a template (`?template=`).
 */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const session = useSessionStore()
const problem = useProblem()
const withStepUp = useStepUp()
const { home, describe } = provideAutomationContext()
const id = useId()

const automationId = computed(() => (route.name === 'automation' ? String(route.params.id) : null))
const automation = shallowRef<AutomationDto | null>(null)
const runs = shallowRef<AutomationRunDto[]>([])
const draft = ref<AutomationDraft>(emptyDraft())
const loading = ref(true)
const loadError = shallowRef<unknown>(null)

usePageTrail(() => [
  { label: t('automations.title'), to: { name: 'automations' } },
  { label: automation.value?.name ?? (automationId.value ? t('automations.one') : t('automations.new')) },
])

// --- Loading and unsaved changes -----------------------------------------------------------------------------------------
const snapshot = () => JSON.stringify(toRequest(draft.value, null))
const saved = ref('')
const dirty = computed(() => !loading.value && snapshot() !== saved.value)

function show(next: AutomationDto): void {
  automation.value = next
  draft.value = toDraft(next)
  saved.value = snapshot()
  // What does not work any more shows right away, on its entry.
  errors.value = toDraftErrors(next.problems.map(({ path, code }) => [path, code] as const))
  saveError.value = ''
}

async function load(): Promise<void> {
  loading.value = true
  loadError.value = null
  try {
    const current = automationId.value
    const [, loaded, history] = await Promise.all([
      home.load(),
      current ? getAutomation({ path: { id: current } }).then(unwrap) : null,
      current ? listAutomationRuns({ path: { id: current } }).then(unwrap) : [],
    ])
    runs.value = history
    if (loaded) show(loaded)
    else {
      automation.value = null
      saved.value = JSON.stringify(toRequest(emptyDraft(), null))
      useTemplate(isTemplate(route.query.template) ? route.query.template : null)
    }
  } catch (error) {
    loadError.value = error
  } finally {
    loading.value = false
  }
}
onMounted(load)
watch(automationId, () => void load())

/** Runs and the next time follow live; the form changes only while nothing in it is unsaved. */
async function refresh(): Promise<void> {
  const current = automationId.value
  if (!current || loading.value || saving.value) return
  try {
    const [loaded, history] = await Promise.all([
      getAutomation({ path: { id: current } }).then(unwrap),
      listAutomationRuns({ path: { id: current } }).then(unwrap),
    ])
    if (automationId.value !== current || saving.value) return
    runs.value = history
    if (!dirty.value && loaded.version !== automation.value?.version) show(loaded)
    // While something is unsaved the old version stays, so saving says that somebody else was faster.
    else automation.value = { ...loaded, version: automation.value?.version ?? loaded.version }
  } catch {
    // The page keeps what it has; the next change or a reload tries again.
  }
}
onAutomationsChanged(() => void refresh())

// --- Templates -----------------------------------------------------------------------------------------------------------
const TEMPLATE_ICONS = {
  'sunset-lights': Sunset,
  'washer-finished': WashingMachine,
  'door-left-open': DoorOpen,
} as const
const template = ref<TemplateId | null>(null)

function useTemplate(chosen: TemplateId | null): void {
  template.value = chosen
  draft.value = chosen
    ? draftFromTemplate(chosen, home.facts.value, (key) => t(`automations.templates.${chosen}.${key}`))
    : emptyDraft()
  errors.value = {}
  saveError.value = ''
}

// --- Entries -------------------------------------------------------------------------------------------------------------
const triggerOptions = computed(() =>
  (['sun', 'time', 'state', 'threshold'] as const).map((value) => ({
    value,
    label: t(`automations.triggers.${value}`),
    icon: TRIGGER_ICONS[value],
  })),
)
const conditionOptions = computed(() =>
  (['state', 'threshold', 'time'] as const).map((value) => ({
    value,
    label: t(`automations.conditions.${value}`),
    icon: CONDITION_ICONS[value]!,
  })),
)
const actionOptions = computed(() =>
  (['command', 'scene', 'delay', 'notify'] as const).map((value) => ({
    value,
    label: t(`automations.steps.${value}`),
    icon: ACTION_ICONS[value],
  })),
)
type Lists = 'triggers' | 'conditions' | 'actions'
function remove(list: Lists, index: number): void {
  draft.value[list].splice(index, 1)
  // The codes belong to positions: check again rather than show them on a neighbour.
  recheck()
}
function moveAction(index: number, by: number): void {
  draft.value.actions = moved(draft.value.actions, index, index + by)
  recheck()
}

// --- Saving --------------------------------------------------------------------------------------------------------------
const errors = ref<DraftErrors>({})
const saveError = ref('')
const saving = ref(false)
const checked = ref(false)
const critical = computed(() => draftIsCritical(home.facts.value, draft.value))

function recheck(): void {
  errors.value = checked.value || automation.value ? draftErrors(home.facts.value, draft.value) : {}
}
// After a first try to save, the messages follow what is typed.
watch(
  draft,
  () => {
    if (checked.value) recheck()
  },
  { deep: true },
)

async function save(): Promise<void> {
  checked.value = true
  saveError.value = ''
  errors.value = draftErrors(home.facts.value, draft.value)
  if (Object.keys(errors.value).length > 0) {
    saveError.value = t('errors.validation.failed')
    return
  }
  saving.value = true
  try {
    const current = automation.value
    const body = toRequest(draft.value, current?.version ?? null)
    const result = await withStepUp(
      async () =>
        unwrap(
          await (current ? updateAutomation({ path: { id: current.id }, body }) : createAutomation({ body })),
        ),
      { title: t('automations.safety.prompt', { name: body.name }) },
    )
    if (!result) return
    checked.value = false
    show(result)
    toast.success(t('automations.toast.saved', { name: result.name }))
    if (!current) await router.replace({ name: 'automation', params: { id: result.id } })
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

// --- Running and deleting ------------------------------------------------------------------------------------------------
const canRun = computed(() => session.hasRole('Admin', 'Member'))
const starting = ref(false)

async function run(): Promise<void> {
  const current = automation.value
  if (!current) return
  starting.value = true
  try {
    const started = await withStepUp(async () => unwrap(await runAutomation({ path: { id: current.id } })), {
      title: t('automations.safety.runPrompt', { name: current.name }),
    })
    if (started) toast.success(t('automations.toast.started', { name: current.name }))
  } catch (error) {
    problem.toastError(error)
  } finally {
    starting.value = false
  }
}

const deleteOpen = ref(false)
const deleting = ref(false)
const deleteError = ref('')
async function confirmDelete(): Promise<void> {
  const current = automation.value
  if (!current) return
  deleting.value = true
  deleteError.value = ''
  try {
    unwrap(await deleteAutomation({ path: { id: current.id } }))
    saved.value = snapshot()
    toast.success(t('automations.toast.deleted', { name: current.name }))
    await router.push({ name: 'automations' })
  } catch (error) {
    deleteError.value = problem.message(error)
  } finally {
    deleting.value = false
  }
}

// --- Leaving with unsaved changes ----------------------------------------------------------------------------------------
const leaveOpen = ref(false)
let leave: ((go: boolean) => void) | undefined
function answerLeave(go: boolean): void {
  leaveOpen.value = false
  leave?.(go)
  leave = undefined
}
onBeforeRouteLeave((to) => {
  // The session ended: the sign-in page must open (the form cannot be saved anyway).
  if (!session.isAdmin || !dirty.value || to.name === 'login') return true
  leaveOpen.value = true
  return new Promise<boolean>((resolve) => {
    leave?.(false)
    leave = resolve
  })
})

useEventListener(window, 'beforeunload', (event: BeforeUnloadEvent) => {
  if (session.isAdmin && dirty.value) event.preventDefault()
})

const time = (value: string) => formatDateTime(value, locale.value, home.home.value?.timeZoneId)
</script>

<template>
  <div>
    <PageHeader
      :eyebrow="t('automations.title')"
      :title="automation?.name ?? (automationId ? t('automations.one') : t('automations.new'))"
      :description="automationId ? undefined : t('automations.newDescription')"
    >
      <template v-if="automation" #meta>
        <p class="text-sm text-muted-foreground" data-slot="next-run">
          <template v-if="!automation.enabled">{{ t('automations.off') }}</template>
          <template v-else-if="automation.nextRunAtUtc">
            {{ t('automations.nextRun', { time: time(automation.nextRunAtUtc) }) }}
          </template>
          <template v-else>{{ t('automations.waiting') }}</template>
        </p>
      </template>
      <template v-if="automation" #actions>
        <Button v-if="canRun" variant="outline" :loading="starting" :disabled="dirty" @click="run">
          <Play />
          {{ t('automations.run') }}
        </Button>
        <Button
          v-if="session.isAdmin"
          variant="ghost"
          size="icon"
          :aria-label="t('common.delete')"
          @click="deleteOpen = true"
        >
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

    <div v-else-if="loading" class="grid max-w-3xl gap-4" :aria-label="t('common.loading')">
      <Skeleton v-for="index in 3" :key="index" class="h-32 w-full rounded-xl" />
    </div>

    <div v-else class="grid max-w-3xl gap-10">
      <Alert v-if="automation?.disabledReason" variant="destructive" role="status">
        <AlertDescription>
          {{ t('automations.disabledBecause') }} {{ describe.error(automation.disabledReason) }}
        </AlertDescription>
      </Alert>

      <!-- Everyone but Admins: what it does, in sentences -->
      <template v-if="!session.isAdmin && automation">
        <section
          v-for="part in [
            { key: 'triggers', lines: automation.definition.triggers.map(describe.trigger) },
            {
              key: 'conditions',
              lines: automation.definition.condition
                ? [describe.condition(automation.definition.condition)]
                : [],
            },
            { key: 'actions', lines: automation.definition.actions.map(describe.action) },
          ].filter((entry) => entry.lines.length > 0)"
          :key="part.key"
          class="grid gap-3"
        >
          <h2 class="font-serif text-xl font-medium">{{ t(`automations.sections.${part.key}`) }}</h2>
          <ul class="grid gap-2 text-sm">
            <li v-for="(line, index) in part.lines" :key="index">{{ line }}</li>
          </ul>
        </section>
      </template>

      <form v-else class="grid gap-10" novalidate @submit.prevent="save">
        <section v-if="!automationId" class="grid gap-3" :aria-label="t('automations.templates.title')">
          <h2 class="text-sm font-medium">{{ t('automations.templates.title') }}</h2>
          <div class="grid gap-3 sm:grid-cols-3">
            <button
              v-for="idea in TEMPLATES"
              :key="idea"
              type="button"
              :aria-pressed="template === idea"
              class="grid content-start gap-2 rounded-xl border bg-card p-4 text-left text-sm shadow-xs transition-colors outline-none hover:border-ring/40 focus-visible:ring-2 focus-visible:ring-ring aria-pressed:border-primary"
              @click="useTemplate(template === idea ? null : idea)"
            >
              <component :is="TEMPLATE_ICONS[idea]" class="size-5 text-primary" aria-hidden="true" />
              <span class="font-medium">{{ t(`automations.templates.${idea}.name`) }}</span>
              <span class="text-muted-foreground">{{ t(`automations.templates.${idea}.description`) }}</span>
            </button>
          </div>
        </section>

        <section class="grid gap-5 sm:grid-cols-[minmax(0,1fr)_auto] sm:items-end">
          <div class="grid gap-2">
            <Label :for="`${id}-name`">{{ t('automations.fields.name') }}</Label>
            <Input
              :id="`${id}-name`"
              v-model="draft.name"
              :maxlength="NAME_MAX"
              autocomplete="off"
              :aria-invalid="errors.name ? 'true' : undefined"
              :aria-describedby="errors.name ? `${id}-name-error` : undefined"
            />
            <p v-if="errors.name" :id="`${id}-name-error`" class="text-sm text-destructive" role="alert">
              {{ describe.error(errors.name[0]!) }}
            </p>
          </div>
          <div class="flex h-control items-center gap-3">
            <Switch :id="`${id}-enabled`" v-model="draft.enabled" />
            <Label :for="`${id}-enabled`">{{ t('automations.fields.enabled') }}</Label>
          </div>
        </section>

        <section class="grid gap-4" data-slot="triggers">
          <header class="grid gap-1">
            <h2 class="font-serif text-xl font-medium">{{ t('automations.sections.triggers') }}</h2>
            <p class="text-sm text-muted-foreground">{{ t('automations.sections.triggersHelp') }}</p>
          </header>
          <ul v-if="draft.triggers.length > 0" class="grid gap-3">
            <EntryCard
              v-for="(entry, index) in draft.triggers"
              :key="entry.key"
              :title="t(`automations.triggers.${entry.value.type}`)"
              :icon="TRIGGER_ICONS[entry.value.type]"
              :errors="errors[`triggers[${index}]`]"
              @remove="remove('triggers', index)"
            >
              <TriggerFields v-model="entry.value" />
            </EntryCard>
          </ul>
          <p v-else-if="errors.triggers" class="text-sm text-destructive" role="alert">
            {{ t('automations.needTrigger') }}
          </p>
          <AddMenu
            :label="t('automations.add.trigger')"
            :options="triggerOptions"
            :disabled="draft.triggers.length >= MAX_TRIGGERS"
            @add="(type) => draft.triggers.push(item(newTrigger(type)))"
          />
        </section>

        <section class="grid gap-4" data-slot="conditions">
          <header class="grid gap-1">
            <h2 class="font-serif text-xl font-medium">{{ t('automations.sections.conditions') }}</h2>
            <p class="text-sm text-muted-foreground">{{ t('automations.sections.conditionsHelp') }}</p>
          </header>
          <ChoiceField
            v-if="draft.conditions.length > 1"
            v-model="draft.match"
            class="sm:max-w-sm"
            :label="t('automations.fields.match')"
            :options="[
              { value: 'all', label: t('automations.match.all') },
              { value: 'any', label: t('automations.match.any') },
            ]"
          />
          <ul v-if="draft.conditions.length > 0" class="grid gap-3">
            <EntryCard
              v-for="(entry, index) in draft.conditions"
              :key="entry.key"
              :title="t(`automations.conditions.${entry.value.condition.type}`)"
              :icon="CONDITION_ICONS[entry.value.condition.type]!"
              :errors="errors[`conditions[${index}]`]"
              @remove="remove('conditions', index)"
            >
              <ConditionFields v-model="entry.value" />
            </EntryCard>
          </ul>
          <AddMenu
            :label="t('automations.add.condition')"
            :options="conditionOptions"
            :disabled="draft.conditions.length >= MAX_CONDITIONS"
            @add="(type) => draft.conditions.push(item({ negate: false, condition: newCondition(type) }))"
          />
        </section>

        <section class="grid gap-4" data-slot="actions">
          <header class="grid gap-1">
            <h2 class="font-serif text-xl font-medium">{{ t('automations.sections.actions') }}</h2>
            <p class="text-sm text-muted-foreground">{{ t('automations.sections.actionsHelp') }}</p>
          </header>
          <ul v-if="draft.actions.length > 0" class="grid gap-3">
            <EntryCard
              v-for="(entry, index) in draft.actions"
              :key="entry.key"
              :title="t(`automations.steps.${entry.value.type}`)"
              :icon="ACTION_ICONS[entry.value.type]"
              :errors="errors[`actions[${index}]`]"
              movable
              :position="index"
              :count="draft.actions.length"
              @move="(by) => moveAction(index, by)"
              @remove="remove('actions', index)"
            >
              <ActionFields v-model="entry.value" />
            </EntryCard>
          </ul>
          <p v-else-if="errors.actions" class="text-sm text-destructive" role="alert">
            {{ t('automations.needAction') }}
          </p>
          <AddMenu
            :label="t('automations.add.action')"
            :options="actionOptions"
            :disabled="draft.actions.length >= MAX_ACTIONS"
            @add="(type) => draft.actions.push(item(newAction(type)))"
          />
          <ChoiceField
            v-model="draft.mode"
            class="sm:max-w-sm"
            :label="t('automations.fields.mode')"
            :options="[
              { value: 'single', label: t('automations.mode.single') },
              { value: 'restart', label: t('automations.mode.restart') },
            ]"
          />
        </section>

        <SafetyNotice
          v-if="critical"
          v-model="draft.allowSafetyCritical"
          :description="t('automations.safety.automation')"
          :errors="errors.allowSafetyCritical"
        />

        <div class="grid gap-4">
          <FormAlert v-if="saveError" :message="saveError" />
          <div class="flex flex-wrap items-center gap-3">
            <Button type="submit" :loading="saving" :disabled="!dirty && !!automation" class="max-sm:w-full">
              <Save />
              {{ automation ? t('common.save') : t('automations.create') }}
            </Button>
            <p v-if="dirty && automation" class="text-sm text-muted-foreground" role="status">
              {{ t('automations.unsaved') }}
            </p>
          </div>
        </div>
      </form>

      <section v-if="automation" class="grid gap-4" data-slot="runs">
        <header class="grid gap-1">
          <h2 class="font-serif text-xl font-medium">{{ t('automations.runs.title') }}</h2>
          <p class="text-sm text-muted-foreground">{{ t('automations.runs.help') }}</p>
        </header>
        <RunHistory :runs="runs" />
      </section>
    </div>

    <AlertDialog :open="deleteOpen" @update:open="(open) => (deleteOpen = open || deleting)">
      <AlertDialogContent v-if="automation">
        <AlertDialogHeader>
          <AlertDialogTitle class="font-serif text-2xl font-medium tracking-tight">
            {{ t('automations.delete.title', { name: automation.name }) }}
          </AlertDialogTitle>
          <AlertDialogDescription>{{ t('automations.delete.description') }}</AlertDialogDescription>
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

    <AlertDialog :open="leaveOpen" @update:open="(open) => !open && answerLeave(false)">
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle class="font-serif text-2xl font-medium tracking-tight">
            {{ t('automations.leave.title') }}
          </AlertDialogTitle>
          <AlertDialogDescription>{{ t('automations.leave.description') }}</AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel>{{ t('automations.leave.stay') }}</AlertDialogCancel>
          <Button variant="destructive" @click="answerLeave(true)">{{ t('automations.leave.go') }}</Button>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  </div>
</template>
