import type {
  AutomationAction,
  AutomationCondition,
  AutomationTrigger,
  ConditionTrace,
  HomeMode,
  PresenceEvent,
  PresenceState,
  SceneCommand,
  StateValue,
  StepTrace,
  TriggerTrace,
  Weekday,
} from '@controlhome/api-client'
import { useI18n } from 'vue-i18n'
import {
  attributeLabel,
  commandLabel,
  formatMeasurement,
  translatedValue,
  valueLabel,
} from '../../components/devices/format'
import { fromStateValue } from '../../lib/stateValue'
import { WEEKDAYS, findCommand, findSchema } from './builder'
import type { AutomationHome } from './useAutomationHome'

type Ref = { endpointId: string; capabilityId: string; attribute: string }

/** "Mon" / "Monday" in the person's language. */
export function weekdayName(day: Weekday, locale: string, style: 'short' | 'long'): string {
  // 2023-01-01 was a Sunday.
  const date = new Date(Date.UTC(2023, 0, 1 + WEEKDAYS.indexOf(day)))
  return new Intl.DateTimeFormat(locale, { weekday: style, timeZone: 'UTC' }).format(date).replace(/\.$/, '')
}

/** "1 hr 30 min", "45 sec". */
export function formatDuration(seconds: number, locale: string): string {
  const parts = [
    ['hour', Math.floor(seconds / 3600)],
    ['minute', Math.floor((seconds % 3600) / 60)],
    ['second', seconds % 60],
  ] as const
  const shown = parts.filter(([, value]) => value > 0)
  return (shown.length > 0 ? shown : [parts[2]])
    .map(([unit, value]) =>
      new Intl.NumberFormat(locale, { style: 'unit', unit, unitDisplay: 'short' }).format(value),
    )
    .join(' ')
}

/** Triggers, conditions, steps and traces as sentences. */
export function useDescribe(home: Pick<AutomationHome, 'facts' | 'nameOf'>) {
  const { t, te, locale } = useI18n()

  const device = (endpointId: string | null | undefined) =>
    home.nameOf(endpointId) ?? t('automations.text.removedDevice')
  const attribute = (ref: Ref) => attributeLabel(ref.attribute, t, te, ref.capabilityId)

  /** A value of an attribute in words: "On", "Finished", "22 °C". */
  function value(ref: Ref, state: StateValue | null | undefined): string {
    const plain = fromStateValue(state)
    if (typeof plain === 'boolean') {
      return (
        translatedValue(ref.attribute, String(plain), t, te) ?? (plain ? t('schema.true') : t('schema.false'))
      )
    }
    if (typeof plain === 'number') return number(ref, plain)
    if (typeof plain === 'string') return valueLabel(ref.attribute, plain, t, te)
    return plain === undefined ? t('device.state.unknown') : JSON.stringify(plain)
  }

  function number(ref: Ref, amount: number): string {
    const schema = findSchema(home.facts.value, ref)
    return formatMeasurement(amount, schema?.type === 'number' ? schema.unit : null, locale.value)
  }

  const days = (weekdays: readonly Weekday[] | null | undefined) =>
    weekdays?.length
      ? ` · ${WEEKDAYS.filter((day) => weekdays.includes(day))
          .map((day) => weekdayName(day, locale.value, 'short'))
          .join(', ')}`
      : ''

  const lasting = (seconds: number | undefined) =>
    seconds ? ` ${t('automations.text.for', { duration: formatDuration(seconds, locale.value) })}` : ''

  function range(ref: Ref & { above?: number | null; below?: number | null }): string {
    const above = ref.above ?? null
    const below = ref.below ?? null
    if (above !== null && below !== null)
      return t('automations.text.between', { from: number(ref, above), to: number(ref, below) })
    if (above !== null) return t('automations.text.above', { value: number(ref, above) })
    if (below !== null) return t('automations.text.below', { value: number(ref, below) })
    return '…'
  }

  const mode = (value: HomeMode) => t(`homeMode.${value}`)

  /** "Ana arrives", "The last person leaves". */
  function movement(event: PresenceEvent, personId: string | null | undefined): string {
    return personId
      ? t(`automations.text.presence.${event}`, { name: person(personId) })
      : t(`automations.text.household.${event}`)
  }

  /** "Ana is at home", "Everybody is away". */
  function presence(state: PresenceState, personId: string | null | undefined): string {
    const where = state === 'unknown' ? 'unknown' : state
    return personId
      ? t(`automations.text.presence.${where}`, { name: person(personId) })
      : t(`automations.text.household.${where}`)
  }
  const person = (id: string) => home.facts.value.people.get(id)?.name ?? t('automations.text.removedPerson')

  function trigger(entry: AutomationTrigger): string {
    switch (entry.type) {
      case 'time':
        return t('automations.text.at', { time: entry.at }) + days(entry.weekdays)
      case 'sun': {
        const offset = entry.offsetMinutes ?? 0
        const when = offset === 0 ? 'at' : offset < 0 ? 'before' : 'after'
        const duration = formatDuration(Math.abs(offset) * 60, locale.value)
        return t(`automations.text.sun.${entry.event}.${when}`, { duration }) + days(entry.weekdays)
      }
      case 'state':
        return (
          `${device(entry.endpointId)}: ` +
          (entry.to
            ? t('automations.text.becomes', { what: attribute(entry), value: value(entry, entry.to) })
            : t('automations.text.changes', { what: attribute(entry) })) +
          lasting(entry.forSeconds)
        )
      case 'threshold':
        return `${device(entry.endpointId)}: ${attribute(entry)} ${range(entry)}${lasting(entry.forSeconds)}`
      case 'presence':
        return movement(entry.event, entry.personId)
      case 'mode':
        return entry.to
          ? t('automations.text.modeBecomes', { mode: mode(entry.to) })
          : t('automations.text.modeChanges')
    }
  }

  function condition(entry: AutomationCondition): string {
    switch (entry.type) {
      case 'all':
      case 'any':
        return entry.conditions
          .map((child) => (isGroup(child) ? `(${condition(child)})` : condition(child)))
          .join(` ${t(`automations.text.join.${entry.type}`)} `)
      case 'not':
        return t('automations.text.not', { what: condition(entry.condition) })
      case 'state':
        return `${device(entry.endpointId)}: ${t('automations.text.is', {
          what: attribute(entry),
          value: value(entry, entry.is),
        })}`
      case 'threshold':
        return `${device(entry.endpointId)}: ${attribute(entry)} ${range(entry)}`
      case 'time': {
        const window =
          entry.after && entry.before
            ? t('automations.text.window', { from: entry.after, to: entry.before })
            : entry.after
              ? t('automations.text.from', { time: entry.after })
              : entry.before
                ? t('automations.text.until', { time: entry.before })
                : ''
        return (window + days(entry.weekdays)).replace(/^ · /, '')
      }
      case 'presence':
        return presence(entry.is, entry.personId)
      case 'mode':
        return t('automations.text.modeIs', { mode: mode(entry.is) })
    }
  }

  const isGroup = (entry: AutomationCondition) => entry.type === 'all' || entry.type === 'any'

  function command(entry: SceneCommand): string {
    const name = entry.command ? commandLabel(entry.command, t, te) : '…'
    const definition = findCommand(home.facts.value, entry)
    const args = Object.entries((entry.arguments ?? {}) as Record<string, unknown>).map(([key, given]) => {
      const schema = definition?.arguments.find((argument) => argument.key === key)?.schema
      if (typeof given === 'number')
        return formatMeasurement(given, schema?.type === 'number' ? schema.unit : null, locale.value)
      if (typeof given === 'boolean') return given ? t('schema.true') : t('schema.false')
      return typeof given === 'string' ? valueLabel(key, given, t, te) : JSON.stringify(given)
    })
    return `${device(entry.endpointId)}: ${name}${args.length > 0 ? ` (${args.join(', ')})` : ''}`
  }

  const scene = (id: string | null | undefined) =>
    t('automations.text.scene', {
      name: (id && home.facts.value.scenes.get(id)?.name) || t('automations.text.removedScene'),
    })

  function action(entry: AutomationAction): string {
    switch (entry.type) {
      case 'command':
        return command(entry)
      case 'scene':
        return scene(entry.sceneId)
      case 'delay':
        return t('automations.text.wait', { duration: formatDuration(entry.seconds, locale.value) })
      case 'notify':
        return t('automations.text.notify', { message: entry.message })
      case 'mode':
        return t('automations.text.setMode', { mode: mode(entry.mode) })
    }
  }

  // --- Traces: what a run recorded, also when the automation was changed since ---------------------------------------------

  const refOf = (trace: {
    endpointId?: string | null
    capabilityId?: string | null
    attribute?: string | null
  }): Ref | undefined =>
    trace.endpointId && trace.capabilityId && trace.attribute
      ? { endpointId: trace.endpointId, capabilityId: trace.capabilityId, attribute: trace.attribute }
      : undefined

  function triggerTrace(trace: TriggerTrace): string {
    if (trace.type === 'manual') return t('automations.text.startedBy', { name: trace.by ?? '?' })
    if (trace.type === 'mode' && trace.mode)
      return t('automations.text.modeBecomes', { mode: mode(trace.mode) })
    if (trace.type === 'presence' && trace.event)
      return movement(trace.event, trace.personId) + (trace.byHand ? ` ${t('automations.text.byHand')}` : '')
    const ref = refOf(trace)
    if (ref)
      return `${device(ref.endpointId)}: ${t('automations.text.becomes', {
        what: attribute(ref),
        value: value(ref, trace.value),
      })}`
    return te(`automations.triggers.${trace.type}`) ? t(`automations.triggers.${trace.type}`) : trace.type
  }

  function conditionTrace(trace: ConditionTrace): string {
    if (trace.type === 'mode' && trace.mode) return t('automations.text.modeWas', { mode: mode(trace.mode) })
    if (trace.type === 'presence' && trace.presence) return presence(trace.presence, trace.personId)
    const ref = refOf(trace)
    if (ref)
      return `${device(ref.endpointId)}: ${t('automations.text.was', {
        what: attribute(ref),
        value: value(ref, trace.actual),
      })}`
    return te(`automations.conditions.${trace.type}`) ? t(`automations.conditions.${trace.type}`) : trace.type
  }

  function stepTrace(trace: StepTrace): string {
    switch (trace.type) {
      case 'command':
        return `${device(trace.endpointId)}: ${commandLabel(trace.command ?? '', t, te)}`
      case 'scene':
        return scene(trace.sceneId)
      case 'delay':
        return t('automations.text.wait', { duration: formatDuration(trace.seconds ?? 0, locale.value) })
      case 'notify':
        return t('automations.text.notify', { message: trace.message ?? '' })
      case 'mode':
        return trace.mode ? t('automations.text.setMode', { mode: mode(trace.mode) }) : trace.type
      default:
        return trace.type
    }
  }

  /** The text of an error code (`errors.<code>`). */
  const error = (code: string) => t(te(`errors.${code}`) ? `errors.${code}` : 'errors.unknown')

  return {
    trigger,
    condition,
    command,
    action,
    value,
    attribute,
    triggerTrace,
    conditionTrace,
    stepTrace,
    error,
  }
}

export type Describe = ReturnType<typeof useDescribe>
