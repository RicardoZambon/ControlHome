import type {
  AutomationAction,
  AutomationCondition,
  AutomationDefinition,
  AutomationDto,
  AutomationTrigger,
  CapabilityDto,
  CommandDefinitionDto,
  DeviceSummaryDto,
  EndpointCapabilityDto,
  EndpointDto,
  PersonDto,
  RunMode,
  SaveAutomationRequest,
  SceneCommand,
  SceneDto,
  StateValue,
  ValueSchema,
} from '@controlhome/api-client'
import {
  allowedValues,
  constraintFor,
  validateFields,
  type SchemaFieldDefinition,
} from '../../components/schema/schema'
import { isSafetyCritical } from '../../composables/useCommand'
import { isRetiredEndpoint } from '../../stores/devices'

/**
 * The form behind the automation builder: a definition (docs/architecture.md, "Automations") as flat lists with stable
 * keys, and back. The form knows one level of conditions ("all of" or "any of", each one possibly negated). Deeper trees
 * (made through the API) stay as they are, shown as one locked entry.
 */

/** Limits of the server (`AutomationLimits`). */
export const NAME_MAX = 100
export const MESSAGE_MAX = 500
export const MAX_TRIGGERS = 20
export const MAX_CONDITIONS = 48
export const MAX_ACTIONS = 50
export const MAX_SECONDS = 24 * 60 * 60
export const MAX_SUN_OFFSET = 12 * 60

export const WEEKDAYS = [
  'sunday',
  'monday',
  'tuesday',
  'wednesday',
  'thursday',
  'friday',
  'saturday',
] as const

export type TriggerType = AutomationTrigger['type']
export type ConditionType = 'state' | 'threshold' | 'time' | 'presence' | 'mode'
export type ActionType = AutomationAction['type']

/** An entry of a list, with a key that survives moving it. */
export interface Item<T> {
  key: number
  value: T
}

export interface ConditionDraft {
  negate: boolean
  /** `all` and `any` only when the form cannot edit it (locked). */
  condition: AutomationCondition
}

export interface AutomationDraft {
  name: string
  enabled: boolean
  mode: RunMode
  triggers: Item<AutomationTrigger>[]
  match: 'all' | 'any'
  conditions: Item<ConditionDraft>[]
  actions: Item<AutomationAction>[]
  allowSafetyCritical: boolean
}

let lastKey = 0
export function item<T>(value: T): Item<T> {
  lastKey += 1
  return { key: lastKey, value }
}

export function emptyDraft(): AutomationDraft {
  return {
    name: '',
    enabled: true,
    mode: 'single',
    triggers: [],
    match: 'all',
    conditions: [],
    actions: [],
    allowSafetyCritical: false,
  }
}

export const isLocked = (condition: AutomationCondition): boolean =>
  condition.type === 'all' || condition.type === 'any' || condition.type === 'not'

function toConditionDraft(condition: AutomationCondition): ConditionDraft {
  return condition.type === 'not' && !isLocked(condition.condition)
    ? { negate: true, condition: condition.condition }
    : { negate: false, condition }
}

export function toDraft(automation: AutomationDto): AutomationDraft {
  const { definition } = automation
  const root = definition.condition
  const group = root && (root.type === 'all' || root.type === 'any') ? root : null
  const conditions = group ? group.conditions : root ? [root] : []
  return {
    name: automation.name,
    enabled: automation.enabled,
    mode: definition.mode ?? 'single',
    triggers: definition.triggers.map((trigger) => item(structuredClone(trigger))),
    match: group?.type ?? 'all',
    conditions: conditions.map((condition) => item(toConditionDraft(structuredClone(condition)))),
    actions: definition.actions.map((action) => item(structuredClone(action))),
    allowSafetyCritical: automation.allowSafetyCritical,
  }
}

/** The request for a draft without errors. It holds no keys, so two equal drafts give equal requests. */
export function toRequest(draft: AutomationDraft, version: number | null): SaveAutomationRequest {
  const conditions = draft.conditions.map(({ value }): AutomationCondition =>
    value.negate ? { type: 'not', condition: value.condition } : value.condition,
  )
  const definition: AutomationDefinition = {
    triggers: draft.triggers.map((entry) => entry.value),
    condition: conditions.length > 0 ? { type: draft.match, conditions } : null,
    actions: draft.actions.map((entry) => entry.value),
    mode: draft.mode,
  }
  return {
    name: draft.name.trim(),
    enabled: draft.enabled,
    definition,
    allowSafetyCritical: draft.allowSafetyCritical,
    version,
  }
}

// --- New entries ---------------------------------------------------------------------------------------------------------

const NO_ATTRIBUTE = { endpointId: '', capabilityId: '', attribute: '' }

export function newTrigger(type: TriggerType): AutomationTrigger {
  switch (type) {
    case 'time':
      return { type, at: '07:00', weekdays: null }
    case 'sun':
      return { type, event: 'sunset', offsetMinutes: 0, weekdays: null }
    case 'state':
      return { type, ...NO_ATTRIBUTE, from: null, to: null, forSeconds: 0 }
    case 'threshold':
      return { type, ...NO_ATTRIBUTE, above: null, below: null, forSeconds: 0 }
    case 'presence':
      return { type, event: 'arrives', personId: null }
    case 'mode':
      return { type, to: 'night' }
  }
}

export function newCondition(type: ConditionType): AutomationCondition {
  switch (type) {
    case 'state':
      return { type, ...NO_ATTRIBUTE, is: { kind: 'null' } }
    case 'threshold':
      return { type, ...NO_ATTRIBUTE, above: null, below: null }
    case 'time':
      return { type, after: '22:00', before: '06:00', weekdays: null }
    case 'presence':
      return { type, is: 'home', personId: null }
    case 'mode':
      return { type, is: 'night' }
  }
}

export function newCommand(): SceneCommand {
  return { endpointId: '', capabilityId: '', command: '', arguments: null }
}

export function newAction(type: ActionType): AutomationAction {
  switch (type) {
    case 'command':
      return { type, ...newCommand(), continueOnError: false }
    case 'scene':
      return { type, sceneId: '', continueOnError: false }
    case 'delay':
      return { type, seconds: 300, continueOnError: false }
    case 'notify':
      return { type, message: '', continueOnError: false }
    case 'mode':
      return { type, mode: 'away', continueOnError: false }
  }
}

// --- The home's devices --------------------------------------------------------------------------------------------------

/** How the builder looks things up; the page fills it from the devices store. */
export interface HomeFacts {
  endpoints: ReadonlyMap<string, { device: DeviceSummaryDto; endpoint: EndpointDto }>
  definitionOf: (capability: EndpointCapabilityDto) => CapabilityDto | undefined
  scenes: ReadonlyMap<string, SceneDto>
  /** Who the reader may see. */
  people: ReadonlyMap<string, PersonDto>
  /** The home's latitude and longitude are set (sunrise and sunset need them). */
  hasLocation: boolean
}

export function findCapability(
  facts: HomeFacts,
  endpointId: string,
  capabilityId: string,
): EndpointCapabilityDto | undefined {
  return facts.endpoints
    .get(endpointId)
    ?.endpoint.capabilities.find((entry) => entry.capabilityId === capabilityId && !entry.retired)
}

export function findSchema(
  facts: HomeFacts,
  ref: { endpointId: string; capabilityId: string; attribute: string },
): ValueSchema | undefined {
  const capability = findCapability(facts, ref.endpointId, ref.capabilityId)
  return (
    capability &&
    facts.definitionOf(capability)?.attributes.find((entry) => entry.key === ref.attribute)?.schema
  )
}

export function findCommand(
  facts: HomeFacts,
  ref: Pick<SceneCommand, 'endpointId' | 'capabilityId' | 'command'>,
): CommandDefinitionDto | undefined {
  const capability = findCapability(facts, ref.endpointId, ref.capabilityId)
  return capability && facts.definitionOf(capability)?.commands.find((entry) => entry.name === ref.command)
}

/** The arguments of a command as form fields, narrowed by what this endpoint accepts. */
export function argumentFields(
  facts: HomeFacts,
  ref: Pick<SceneCommand, 'endpointId' | 'capabilityId' | 'command'>,
  label: (key: string) => string = (key) => key,
): SchemaFieldDefinition[] {
  const constraints = findCapability(facts, ref.endpointId, ref.capabilityId)?.constraints
  return (findCommand(facts, ref)?.arguments ?? []).map((argument) => ({
    key: argument.key,
    label: label(argument.key),
    schema: argument.schema,
    required: argument.required,
    constraint: constraintFor(constraints, argument.attribute ?? argument.key),
  }))
}

/** Whether a command needs a safety PIN on this endpoint (always, by the device's class, or because an Admin asked for it). */
export function isCritical(
  facts: HomeFacts,
  ref: Pick<SceneCommand, 'endpointId' | 'capabilityId' | 'command'>,
): boolean {
  const target = facts.endpoints.get(ref.endpointId)
  // A protected control that is gone may be any of the others now: then the whole device asks (as the server does).
  const requiresPin =
    target?.endpoint.requiresPin ||
    target?.device.endpoints.some((endpoint) => endpoint.requiresPin && isRetiredEndpoint(endpoint))
  return isSafetyCritical(findCommand(facts, ref), target?.device.deviceClass, requiresPin)
}

export function draftIsCritical(facts: HomeFacts, draft: AutomationDraft): boolean {
  return draft.actions.some(({ value }) =>
    value.type === 'command'
      ? isCritical(facts, value)
      : value.type === 'scene' && facts.scenes.get(value.sceneId)?.safetyCritical === true,
  )
}

// --- Checks before saving ------------------------------------------------------------------------------------------------

/** Error codes by path (`triggers[0]`, `conditions[1]`, `actions[2]`), like the server's field errors. */
export type DraftErrors = Record<string, string[]>

const MISSING = 'automations.reference_missing'
const REQUIRED = 'automations.required'
const INVALID = 'automations.invalid_value'

const isTime = (text: string | null | undefined) => !!text && /^([01]\d|2[0-3]):[0-5]\d$/.test(text)
const isNumber = (value: unknown): value is number => typeof value === 'number' && Number.isFinite(value)

function attributeError(
  facts: HomeFacts,
  ref: { endpointId: string; capabilityId: string; attribute: string },
) {
  if (!ref.endpointId || !ref.attribute) return REQUIRED
  if (facts.endpoints.get(ref.endpointId)?.device.belongsToPerson) return 'automations.person_device'
  return findSchema(facts, ref) ? undefined : MISSING
}

/** Without a person it is about everybody who shares where they are. */
function personError(
  facts: HomeFacts,
  personId: string | null | undefined,
  critical: boolean,
): string | undefined {
  // The household grows when somebody starts to share, so it opens nothing.
  if (!personId) return critical ? 'automations.person_required' : undefined
  const person = facts.people.get(personId)
  if (!person) return MISSING
  return person.shared ? undefined : 'automations.person_not_shared'
}

/** A value from another device, or a text that is no number, would never match. */
function valueError(
  facts: HomeFacts,
  ref: { endpointId: string; capabilityId: string; attribute: string },
  value: StateValue | null | undefined,
): string | undefined {
  const schema = findSchema(facts, ref)
  if (!schema || !value || value.kind === 'null') return undefined
  switch (schema.type) {
    case 'bool':
      return value.kind === 'bool' ? undefined : INVALID
    case 'number':
      return isNumber(value.n) ? undefined : INVALID
    case 'enum':
    case 'momentary': {
      const constraints = findCapability(facts, ref.endpointId, ref.capabilityId)?.constraints
      return allowedValues(schema, constraintFor(constraints, ref.attribute)).includes(value.s ?? '')
        ? undefined
        : INVALID
    }
    default:
      return undefined
  }
}

function rangeError(range: { above?: number | null; below?: number | null }): string | undefined {
  const above = range.above ?? null
  const below = range.below ?? null
  if (above === null && below === null) return REQUIRED
  if ((above !== null && !isNumber(above)) || (below !== null && !isNumber(below))) return INVALID
  return above !== null && below !== null && above >= below ? INVALID : undefined
}

const secondsError = (seconds: unknown, min: number) =>
  Number.isInteger(seconds) && (seconds as number) >= min && (seconds as number) <= MAX_SECONDS
    ? undefined
    : INVALID

function triggerErrors(
  facts: HomeFacts,
  trigger: AutomationTrigger,
  critical: boolean,
): (string | undefined)[] {
  switch (trigger.type) {
    case 'time':
      return [isTime(trigger.at) ? undefined : 'automations.invalid_time']
    case 'sun': {
      const offset = trigger.offsetMinutes ?? 0
      return [
        facts.hasLocation ? undefined : 'automations.location_required',
        Number.isInteger(offset) && Math.abs(offset) <= MAX_SUN_OFFSET ? undefined : INVALID,
      ]
    }
    case 'state':
      return [
        attributeError(facts, trigger),
        valueError(facts, trigger, trigger.from),
        valueError(facts, trigger, trigger.to),
        secondsError(trigger.forSeconds ?? 0, 0),
      ]
    case 'threshold':
      return [attributeError(facts, trigger), rangeError(trigger), secondsError(trigger.forSeconds ?? 0, 0)]
    case 'presence':
      return [personError(facts, trigger.personId, critical)]
    case 'mode':
      return [critical ? 'automations.mode_not_safety_critical' : undefined]
  }
}

function conditionErrors(
  facts: HomeFacts,
  condition: AutomationCondition,
  critical: boolean,
): (string | undefined)[] {
  switch (condition.type) {
    case 'state':
      return [
        attributeError(facts, condition) ?? (condition.is.kind === 'null' ? REQUIRED : undefined),
        valueError(facts, condition, condition.is),
      ]
    case 'threshold':
      return [attributeError(facts, condition), rangeError(condition)]
    case 'time':
      return [
        condition.after || condition.before || condition.weekdays?.length ? undefined : REQUIRED,
        condition.after && !isTime(condition.after) ? 'automations.invalid_time' : undefined,
        condition.before && !isTime(condition.before) ? 'automations.invalid_time' : undefined,
      ]
    case 'presence':
      return [personError(facts, condition.personId, critical)]
    case 'mode':
      return [critical ? 'automations.mode_not_safety_critical' : undefined]
    default:
      return []
  }
}

export function commandErrors(facts: HomeFacts, command: SceneCommand): (string | undefined)[] {
  if (!command.endpointId || !command.command) return [REQUIRED]
  if (!findCommand(facts, command)) return [MISSING]
  const values = (command.arguments ?? {}) as Record<string, unknown>
  return Object.values(validateFields(argumentFields(facts, command), values)).map((kind) =>
    kind === 'required' ? REQUIRED : INVALID,
  )
}

function actionErrors(facts: HomeFacts, action: AutomationAction): (string | undefined)[] {
  switch (action.type) {
    case 'command':
      return commandErrors(facts, action)
    case 'scene':
      return [!action.sceneId ? REQUIRED : facts.scenes.has(action.sceneId) ? undefined : MISSING]
    case 'delay':
      return [secondsError(action.seconds, 1)]
    case 'notify':
      return [
        action.message.trim() ? undefined : REQUIRED,
        action.message.length > MESSAGE_MAX ? 'automations.too_many' : undefined,
      ]
    case 'mode':
      return []
  }
}

function collect(errors: DraftErrors, path: string, codes: (string | undefined)[]): void {
  const found = [...new Set(codes.filter((code): code is string => !!code))]
  if (found.length > 0) errors[path] = found
}

export function draftErrors(facts: HomeFacts, draft: AutomationDraft): DraftErrors {
  const errors: DraftErrors = {}
  const critical = draftIsCritical(facts, draft)
  collect(errors, 'name', [draft.name.trim() ? undefined : REQUIRED])
  collect(errors, 'triggers', [draft.triggers.length > 0 ? undefined : REQUIRED])
  collect(errors, 'actions', [draft.actions.length > 0 ? undefined : REQUIRED])
  draft.triggers.forEach(({ value }, index) =>
    collect(errors, `triggers[${index}]`, triggerErrors(facts, value, critical)),
  )
  draft.conditions.forEach(({ value }, index) =>
    collect(errors, `conditions[${index}]`, conditionErrors(facts, value.condition, critical)),
  )
  draft.actions.forEach(({ value }, index) =>
    collect(errors, `actions[${index}]`, actionErrors(facts, value)),
  )
  if (critical && !draft.allowSafetyCritical)
    errors.allowSafetyCritical = ['automations.safety_permission_required']
  return errors
}

/**
 * The server's field errors (or an automation's `problems`) on the form's paths:
 * `definition.condition.conditions[1].condition.is` belongs to `conditions[1]`.
 */
export function toDraftErrors(errors: Iterable<readonly [path: string, code: string]>): DraftErrors {
  const result: DraftErrors = {}
  for (const [path, code] of errors) {
    const match = /^(?:definition\.)?(?:condition\.)?(triggers|conditions|actions|commands)(\[\d+\])?/i.exec(
      path,
    )
    const key = match
      ? `${match[1]!.toLowerCase()}${match[2] ?? ''}`
      : /^definition\.condition/i.test(path)
        ? 'conditions[0]'
        : code === 'automations.safety_permission_required'
          ? 'allowSafetyCritical'
          : path.charAt(0).toLowerCase() + path.slice(1)
    const codes = (result[key] ??= [])
    if (!codes.includes(code)) codes.push(code)
  }
  return result
}

/** The list with the entry at `from` moved to `to` (unchanged when `to` is outside). */
export function moved<T>(list: readonly T[], from: number, to: number): T[] {
  const next = [...list]
  if (to < 0 || to >= next.length) return next
  next.splice(to, 0, ...next.splice(from, 1))
  return next
}
