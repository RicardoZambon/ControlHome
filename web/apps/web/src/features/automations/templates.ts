import type {
  AttributeDto,
  DeviceSummaryDto,
  EndpointCapabilityDto,
  EndpointDto,
} from '@controlhome/api-client'
import {
  emptyDraft,
  findCapability,
  item,
  newAction,
  newTrigger,
  type AutomationDraft,
  type HomeFacts,
} from './builder'

/** Ideas that fill the builder. A device they need is the first fitting one, or left open for the person to choose. */
export const TEMPLATES = [
  'sunset-lights',
  'washer-finished',
  'door-left-open',
  'everybody-left',
  'somebody-home',
] as const
export type TemplateId = (typeof TEMPLATES)[number]

export const isTemplate = (value: unknown): value is TemplateId => TEMPLATES.includes(value as TemplateId)

function firstEndpoint(
  facts: HomeFacts,
  fits: (device: DeviceSummaryDto, endpoint: EndpointDto) => boolean,
): string {
  for (const [id, { device, endpoint }] of facts.endpoints) if (fits(device, endpoint)) return id
  return ''
}

const reports = (capability: EndpointCapabilityDto | undefined, key: string): boolean =>
  !!capability?.attributes.some((attribute: AttributeDto) => attribute.key === key)

/** `text` gives the texts of the template in the person's language: the automation's name and its message. */
export function draftFromTemplate(
  id: TemplateId,
  facts: HomeFacts,
  text: (key: 'name' | 'message') => string,
): AutomationDraft {
  const draft = { ...emptyDraft(), name: text('name') }
  const has = (endpointId: string, capabilityId: string, key: string) =>
    reports(findCapability(facts, endpointId, capabilityId), key)

  switch (id) {
    case 'sunset-lights': {
      const light = firstEndpoint(
        facts,
        (device, endpoint) => device.deviceClass === 'light' && has(endpoint.id, 'switch', 'on'),
      )
      draft.triggers = [item(newTrigger('sun'))]
      draft.actions = [
        item({
          ...newAction('command'),
          ...(light && { endpointId: light, capabilityId: 'switch', command: 'turnOn' }),
        } as AutomationDraft['actions'][number]['value']),
      ]
      break
    }
    case 'washer-finished': {
      const washer =
        firstEndpoint(
          facts,
          (device, endpoint) =>
            device.deviceClass === 'washer' && has(endpoint.id, 'applianceCycle', 'machineState'),
        ) || firstEndpoint(facts, (_, endpoint) => has(endpoint.id, 'applianceCycle', 'machineState'))
      draft.triggers = [
        item({
          type: 'state',
          endpointId: washer,
          capabilityId: washer && 'applianceCycle',
          attribute: washer && 'machineState',
          from: null,
          to: washer ? { kind: 'string', s: 'finished' } : null,
          forSeconds: 0,
        }),
      ]
      draft.actions = [item({ type: 'notify', message: text('message'), continueOnError: false })]
      break
    }
    case 'door-left-open': {
      const door = firstEndpoint(facts, (_, endpoint) => has(endpoint.id, 'contact', 'open'))
      draft.triggers = [
        item({
          type: 'state',
          endpointId: door,
          capabilityId: door && 'contact',
          attribute: door && 'open',
          from: null,
          to: door ? { kind: 'bool', b: true } : null,
          forSeconds: 600,
        }),
      ]
      draft.actions = [item({ type: 'notify', message: text('message'), continueOnError: false })]
      break
    }
    case 'everybody-left':
    case 'somebody-home': {
      const leaves = id === 'everybody-left'
      draft.triggers = [item({ type: 'presence', event: leaves ? 'leaves' : 'arrives', personId: null })]
      draft.actions = [item({ type: 'mode', mode: leaves ? 'away' : 'home', continueOnError: false })]
      break
    }
  }
  return draft
}
