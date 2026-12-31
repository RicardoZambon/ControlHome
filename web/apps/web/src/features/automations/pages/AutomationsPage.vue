<script setup lang="ts">
import {
  activateScene,
  listAutomations,
  setAutomationEnabled,
  type AutomationDto,
  type SceneDto,
} from '@controlhome/api-client'
import {
  Alert,
  AlertDescription,
  Button,
  Skeleton,
  Switch,
  Tabs,
  TabsContent,
  TabsList,
  TabsTrigger,
  toast,
} from '@controlhome/ui'
import { CircleAlert, Pencil, Play, Plus, RefreshCw } from '@lucide/vue'
import { computed, onMounted, ref, shallowRef } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute, useRouter } from 'vue-router'
import PageHeader from '../../../components/PageHeader.vue'
import { useProblem } from '../../../composables/useProblem'
import { useStepUp } from '../../../composables/useStepUp'
import { formatDateTime } from '../../../lib/format'
import { unwrap } from '../../../lib/problem'
import { useSessionStore } from '../../../stores/session'
import RunStatusBadge from '../components/RunStatusBadge.vue'
import { provideAutomationContext } from '../context'
import { onAutomationsChanged } from '../useAutomationHome'

/** What the home does by itself (automations), and commands sent together at a tap (scenes). */
const { t, locale } = useI18n()
const route = useRoute()
const router = useRouter()
const session = useSessionStore()
const problem = useProblem()
const withStepUp = useStepUp()
const { home, describe } = provideAutomationContext()

const automations = shallowRef<AutomationDto[]>([])
const loading = ref(true)
const loadError = shallowRef<unknown>(null)

const tab = computed({
  get: () => (route.query.tab === 'scenes' ? 'scenes' : 'automations'),
  set: (value) => void router.replace({ query: value === 'scenes' ? { tab: 'scenes' } : {} }),
})

let fetches = 0
async function fetchAll(): Promise<void> {
  const current = ++fetches
  const [list] = await Promise.all([listAutomations().then(unwrap), home.load()])
  // Changes may come fast: an older answer must not replace a newer one.
  if (current === fetches) automations.value = list
}
async function load(): Promise<void> {
  loading.value = true
  loadError.value = null
  try {
    await fetchAll()
  } catch (error) {
    loadError.value = error
  } finally {
    loading.value = false
  }
}
onMounted(load)
onAutomationsChanged(() => {
  // A failed refresh keeps the list; the next change tries again.
  if (!loading.value) fetchAll().catch(() => undefined)
})

const time = (value: string) => formatDateTime(value, locale.value, home.home.value?.timeZoneId)

function summary(automation: AutomationDto): string {
  const { triggers, actions } = automation.definition
  const more = (count: number) => (count > 1 ? ` +${count - 1}` : '')
  return `${describe.trigger(triggers[0]!)}${more(triggers.length)} → ${describe.action(actions[0]!)}${more(actions.length)}`
}

const switching = ref<string | null>(null)
async function setEnabled(automation: AutomationDto, enabled: boolean): Promise<void> {
  switching.value = automation.id
  try {
    const saved = unwrap(await setAutomationEnabled({ path: { id: automation.id }, body: { enabled } }))
    automations.value = automations.value.map((entry) => (entry.id === saved.id ? saved : entry))
  } catch (error) {
    problem.toastError(error)
  } finally {
    switching.value = null
  }
}

const canActivate = computed(() => session.hasRole('Admin', 'Member'))
const activating = ref<string | null>(null)
async function activate(scene: SceneDto): Promise<void> {
  activating.value = scene.id
  try {
    const result = await withStepUp(async () => unwrap(await activateScene({ path: { id: scene.id } })), {
      title: t('automations.safety.scenePrompt', { name: scene.name }),
    })
    if (!result) return
    const failed = result.results.filter((entry) => !entry.succeeded)
    if (failed.length === 0) toast.success(t('automations.toast.activated', { name: scene.name }))
    else
      toast.warning(t('automations.toast.partly', { name: scene.name }), {
        description: failed
          .map(
            (entry) => `${home.nameOf(entry.endpointId) ?? '?'}: ${describe.error(entry.code ?? 'unknown')}`,
          )
          .join('\n'),
      })
  } catch (error) {
    problem.toastError(error)
  } finally {
    activating.value = null
  }
}
</script>

<template>
  <div>
    <PageHeader
      :eyebrow="t('automations.eyebrow')"
      :title="t('automations.title')"
      :description="t('automations.description')"
    >
      <template v-if="session.isAdmin" #actions>
        <Button as-child class="max-sm:w-full">
          <RouterLink :to="{ name: tab === 'scenes' ? 'scene-new' : 'automation-new' }">
            <Plus />
            {{ tab === 'scenes' ? t('automations.scenes.new') : t('automations.new') }}
          </RouterLink>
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

    <Tabs v-else v-model="tab" class="gap-6">
      <TabsList>
        <TabsTrigger value="automations">{{ t('automations.title') }}</TabsTrigger>
        <TabsTrigger value="scenes">{{ t('automations.scenes.title') }}</TabsTrigger>
      </TabsList>

      <div v-if="loading" class="grid gap-3" :aria-label="t('common.loading')">
        <Skeleton v-for="index in 3" :key="index" class="h-20 w-full rounded-xl" />
      </div>

      <template v-else>
        <TabsContent value="automations">
          <p v-if="automations.length === 0" class="rounded-xl border bg-card p-6 text-muted-foreground">
            {{ session.isAdmin ? t('automations.empty') : t('automations.emptyMember') }}
          </p>
          <ul v-else class="grid gap-3" :aria-label="t('automations.title')">
            <li
              v-for="automation in automations"
              :key="automation.id"
              class="relative flex items-center gap-4 rounded-xl border bg-card p-4 shadow-xs transition-colors has-[a:focus-visible]:ring-2 has-[a:focus-visible]:ring-ring hover:border-ring/40 sm:p-5"
              data-slot="automation"
            >
              <div class="grid min-w-0 flex-1 gap-1">
                <h2 class="truncate font-medium">
                  <RouterLink
                    :to="{ name: 'automation', params: { id: automation.id } }"
                    class="outline-none after:absolute after:inset-0 after:content-['']"
                  >
                    {{ automation.name }}
                  </RouterLink>
                </h2>
                <p class="text-sm text-muted-foreground">{{ summary(automation) }}</p>
                <p
                  v-if="automation.disabledReason || automation.problems.length > 0"
                  class="flex items-start gap-1.5 text-sm text-destructive"
                >
                  <CircleAlert class="mt-0.5 size-4 shrink-0" aria-hidden="true" />
                  {{ describe.error(automation.disabledReason ?? automation.problems[0]!.code) }}
                </p>
                <p
                  v-if="automation.lastRun || automation.nextRunAtUtc"
                  class="flex flex-wrap items-center gap-x-3 gap-y-1 pt-1 text-xs text-muted-foreground"
                >
                  <span v-if="automation.lastRun" class="flex items-center gap-2">
                    {{ time(automation.lastRun.startedAtUtc) }}
                    <RunStatusBadge :status="automation.lastRun.status" />
                  </span>
                  <span v-if="automation.nextRunAtUtc">
                    {{ t('automations.nextRun', { time: time(automation.nextRunAtUtc) }) }}
                  </span>
                </p>
              </div>
              <Switch
                v-if="session.isAdmin"
                class="relative z-10"
                :model-value="automation.enabled"
                :disabled="switching === automation.id"
                :aria-label="t('automations.enable', { name: automation.name })"
                @update:model-value="(enabled: boolean) => setEnabled(automation, enabled)"
              />
              <span v-else-if="!automation.enabled" class="text-sm text-muted-foreground">
                {{ t('device.state.off') }}
              </span>
            </li>
          </ul>
        </TabsContent>

        <TabsContent value="scenes">
          <p
            v-if="home.scenes.value.length === 0"
            class="rounded-xl border bg-card p-6 text-muted-foreground"
          >
            {{ session.isAdmin ? t('automations.scenes.empty') : t('automations.scenes.emptyMember') }}
          </p>
          <ul v-else class="grid gap-3 sm:grid-cols-2" :aria-label="t('automations.scenes.title')">
            <li
              v-for="scene in home.scenes.value"
              :key="scene.id"
              class="flex items-center gap-3 rounded-xl border bg-card p-4 shadow-xs sm:p-5"
              data-slot="scene"
            >
              <div class="grid min-w-0 flex-1 gap-1">
                <h2 class="truncate font-medium">{{ scene.name }}</h2>
                <p class="text-sm text-muted-foreground">
                  {{ t('automations.scenes.count', scene.commands.length) }}
                </p>
                <p v-if="scene.problems.length > 0" class="text-sm text-destructive">
                  {{ describe.error(scene.problems[0]!.code) }}
                </p>
              </div>
              <Button v-if="session.isAdmin" as-child variant="ghost" size="icon">
                <RouterLink
                  :to="{ name: 'scene', params: { id: scene.id } }"
                  :aria-label="t('automations.scenes.edit', { name: scene.name })"
                >
                  <Pencil />
                </RouterLink>
              </Button>
              <Button
                v-if="canActivate"
                variant="outline"
                :loading="activating === scene.id"
                :disabled="activating !== null"
                :aria-label="t('automations.scenes.activate', { name: scene.name })"
                @click="activate(scene)"
              >
                <Play />
                {{ t('automations.scenes.activateShort') }}
              </Button>
            </li>
          </ul>
        </TabsContent>
      </template>
    </Tabs>
  </div>
</template>
