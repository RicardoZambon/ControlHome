import type { AutomationDefinition, AutomationDto, SceneDto } from '@controlhome/api-client'
import { describe, expect, it } from 'vitest'
import { CATALOGUE, basicHome, bool, str } from '../../test/devices'
import { person } from '../../test/people'
import {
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
  type HomeFacts,
} from './builder'
import { draftFromTemplate } from './templates'

const facts = (extra: Partial<HomeFacts> = {}): HomeFacts => ({
  endpoints: new Map(
    basicHome().flatMap((device) =>
      device.endpoints.map((endpoint) => [endpoint.id, { device, endpoint }] as const),
    ),
  ),
  definitionOf: (capability) => CATALOGUE.find((entry) => entry.id === capability.capabilityId),
  scenes: new Map(),
  people: new Map(),
  hasLocation: true,
  ...extra,
})

const automation = (definition: AutomationDefinition): AutomationDto => ({
  id: 'a1',
  name: 'Evening',
  enabled: true,
  disabledReason: null,
  definition,
  allowSafetyCritical: false,
  safetyCritical: false,
  problems: [],
  nextRunAtUtc: null,
  lastRun: null,
  version: 3,
  updatedAtUtc: '2026-10-12T10:00:00Z',
})

const lightOn = {
  type: 'command',
  endpointId: 'e-light',
  capabilityId: 'switch',
  command: 'turnOn',
  arguments: null,
  continueOnError: false,
} as const
const doorOpen = {
  type: 'state',
  endpointId: 'e-contact',
  capabilityId: 'contact',
  attribute: 'open',
  is: bool(true),
} as const

const doorOpenRef = { endpointId: 'e-contact', capabilityId: 'contact', attribute: 'open' }

const valid = (change: Partial<AutomationDraft> = {}): AutomationDraft => ({
  ...emptyDraft(),
  name: 'Evening',
  triggers: [item(newTrigger('sun'))],
  actions: [item({ ...lightOn })],
  ...change,
})

describe('definition ↔ draft', () => {
  it('gives back the definition it was made from', () => {
    const definition: AutomationDefinition = {
      triggers: [{ type: 'time', at: '07:00', weekdays: ['monday'] }],
      condition: {
        type: 'any',
        conditions: [
          { type: 'not', condition: { ...doorOpen } },
          // Deeper than the form shows: it must survive a save untouched.
          { type: 'all', conditions: [{ ...doorOpen }, { type: 'time', after: '22:00', before: null }] },
          { type: 'not', condition: { type: 'any', conditions: [{ ...doorOpen }] } },
        ],
      },
      actions: [{ ...lightOn }, { type: 'delay', seconds: 60, continueOnError: false }],
      mode: 'restart',
    }
    const draft = toDraft(automation(definition))
    expect(draft.conditions.map((entry) => entry.value.negate)).toEqual([true, false, false])
    expect(toRequest(draft, 3)).toEqual({
      name: 'Evening',
      enabled: true,
      definition,
      allowSafetyCritical: false,
      version: 3,
    })
  })

  it('wraps a single condition in a group, and sends no condition when there is none', () => {
    const single = toDraft(
      automation({ triggers: [], condition: { ...doorOpen }, actions: [], mode: 'single' }),
    )
    expect(toRequest(single, 1).definition.condition).toEqual({ type: 'all', conditions: [doorOpen] })
    expect(toRequest(valid(), null).definition.condition).toBeNull()
  })

  it('does not share objects with the loaded automation', () => {
    const loaded = automation({ triggers: [], condition: null, actions: [{ ...lightOn }], mode: 'single' })
    const draft = toDraft(loaded)
    Object.assign(draft.actions[0]!.value, { command: 'turnOff' })
    expect(loaded.definition.actions[0]).toEqual(lightOn)
  })
})

describe('people and modes', () => {
  const people = new Map([
    ['p1', person('p1', 'Ana')],
    ['p2', person('p2', 'Bia', false)],
  ])
  const arrives = (personId: string | null) =>
    valid({ triggers: [item({ type: 'presence', event: 'arrives', personId })] })

  it('needs a person who shares where they are, or the household', () => {
    expect(draftErrors(facts({ people }), arrives(null))).toEqual({})
    expect(draftErrors(facts({ people }), arrives('p1'))).toEqual({})
    expect(draftErrors(facts({ people }), arrives('p2'))).toEqual({
      'triggers[0]': ['automations.person_not_shared'],
    })
    expect(draftErrors(facts({ people }), arrives('gone'))).toEqual({
      'triggers[0]': ['automations.reference_missing'],
    })
    const condition = { type: 'presence', is: 'home', personId: 'p2' } as const
    expect(
      draftErrors(facts({ people }), valid({ conditions: [item({ negate: false, condition })] })),
    ).toEqual({ 'conditions[0]': ['automations.person_not_shared'] })
  })

  it('never lets the mode start a safety-critical command, also when it is allowed', () => {
    const unlock = {
      ...lightOn,
      endpointId: 'e-lock',
      capabilityId: 'lock',
      command: 'unlock',
    }
    const draft = valid({
      triggers: [item(newTrigger('sun')), item(newTrigger('mode'))],
      actions: [item(unlock)],
      allowSafetyCritical: true,
    })
    expect(draftErrors(facts(), draft)).toEqual({ 'triggers[1]': ['automations.mode_not_safety_critical'] })

    // The household may grow, so the person must be named; the mode does not count as a condition either.
    const household = valid({
      triggers: [item({ type: 'presence', event: 'arrives', personId: null })],
      conditions: [
        item({ negate: false, condition: { type: 'mode', is: 'home' } }),
        item({ negate: false, condition: { type: 'presence', is: 'home', personId: null } }),
      ],
      actions: [item(unlock)],
      allowSafetyCritical: true,
    })
    expect(draftErrors(facts(), household)).toEqual({
      'triggers[0]': ['automations.person_required'],
      'conditions[0]': ['automations.mode_not_safety_critical'],
      'conditions[1]': ['automations.person_required'],
    })
  })

  it("does not use the hidden values of a person's device", () => {
    const home = facts()
    const { device, endpoint } = home.endpoints.get('e-contact')!
    const endpoints = new Map([['e-contact', { device: { ...device, belongsToPerson: true }, endpoint }]])
    expect(
      draftErrors(
        facts({ endpoints }),
        valid({
          conditions: [item({ negate: false, condition: { ...doorOpen } })],
          actions: [item(newAction('mode'))],
        }),
      ),
    ).toEqual({ 'conditions[0]': ['automations.person_device'] })
  })
})

describe('checks before saving', () => {
  it('accepts a complete automation', () => {
    expect(draftErrors(facts(), valid())).toEqual({})
  })

  it('asks for a name, a trigger and an action', () => {
    expect(Object.keys(draftErrors(facts(), emptyDraft()))).toEqual(['name', 'triggers', 'actions'])
  })

  it.each([
    [
      'a trigger without a device',
      valid({ triggers: [item(newTrigger('state'))] }),
      'triggers[0]',
      'required',
    ],
    [
      'a device that is gone',
      valid({ actions: [item({ ...lightOn, endpointId: 'gone' })] }),
      'actions[0]',
      'reference_missing',
    ],
    [
      'an empty time',
      valid({ triggers: [item({ type: 'time' as const, at: '' })] }),
      'triggers[0]',
      'invalid_time',
    ],
    [
      'sun minutes still empty',
      valid({
        triggers: [item({ type: 'sun' as const, event: 'sunset' as const, offsetMinutes: Number.NaN })],
      }),
      'triggers[0]',
      'invalid_value',
    ],
    [
      'a range upside down',
      valid({
        triggers: [
          item({
            type: 'threshold' as const,
            endpointId: 'e-ac',
            capabilityId: 'temperature',
            attribute: 'temperature',
            above: 30,
            below: 20,
          }),
        ],
      }),
      'triggers[0]',
      'invalid_value',
    ],
    [
      'a condition without a value',
      valid({
        conditions: [item({ negate: false, condition: { ...doorOpen, is: { kind: 'null' as const } } })],
      }),
      'conditions[0]',
      'required',
    ],
    [
      'a wait of nothing',
      valid({ actions: [item({ type: 'delay' as const, seconds: 0 })] }),
      'actions[0]',
      'invalid_value',
    ],
    [
      'a number that is none',
      valid({
        conditions: [
          item({
            negate: false,
            condition: {
              type: 'state' as const,
              endpointId: 'e-ac',
              capabilityId: 'temperature',
              attribute: 'temperature',
              is: { kind: 'number' as const, n: Number.NaN },
            },
          }),
        ],
      }),
      'conditions[0]',
      'invalid_value',
    ],
    [
      'a value from another device',
      valid({ triggers: [item({ type: 'state' as const, ...doorOpenRef, to: str('ajar') })] }),
      'triggers[0]',
      'invalid_value',
    ],
    ['an empty message', valid({ actions: [item(newAction('notify'))] }), 'actions[0]', 'required'],
    [
      'a value the device cannot take',
      valid({
        actions: [item({ ...lightOn, capabilityId: 'level', command: 'setLevel', arguments: { level: 0 } })],
      }),
      'actions[0]',
      'invalid_value',
    ],
  ])('finds %s', (_, draft, path, code) => {
    expect(draftErrors(facts(), draft)).toEqual({ [path]: [`automations.${code}`] })
  })

  it('needs the location of the home for the sun', () => {
    expect(draftErrors(facts({ hasLocation: false }), valid())).toEqual({
      'triggers[0]': ['automations.location_required'],
    })
  })

  it('needs an explicit permission for safety-critical commands, also inside a scene', () => {
    const unlock = { ...lightOn, endpointId: 'e-lock', capabilityId: 'lock', command: 'unlock' }
    const direct = valid({ actions: [item(unlock)] })
    expect(draftErrors(facts(), direct)).toEqual({
      allowSafetyCritical: ['automations.safety_permission_required'],
    })
    expect(draftErrors(facts(), { ...direct, allowSafetyCritical: true })).toEqual({})
    // Locking is fail-safe.
    expect(draftIsCritical(facts(), valid({ actions: [item({ ...unlock, command: 'lock' })] }))).toBe(false)

    // A control for which an Admin asked for the PIN needs the approval too.
    const plug = [...facts().endpoints.values()].find(({ device }) => device.deviceClass === 'outlet')!
    const turnOn = valid({
      actions: [
        item({
          type: 'command' as const,
          endpointId: plug.endpoint.id,
          capabilityId: 'switch',
          command: 'turnOn',
          arguments: null,
        }),
      ],
    })
    const pinned = new Map([
      [plug.endpoint.id, { ...plug, endpoint: { ...plug.endpoint, requiresPin: true } }],
    ])
    expect(draftIsCritical(facts(), turnOn)).toBe(false)
    expect(draftIsCritical(facts({ endpoints: pinned }), turnOn)).toBe(true)

    // The protected control is gone: every other control of its device needs the approval.
    const beside = (retired: boolean) => {
      const other = {
        ...plug.endpoint,
        id: 'e-other',
        requiresPin: true,
        capabilities: plug.endpoint.capabilities.map((capability) => ({ ...capability, retired })),
      }
      const device = { ...plug.device, endpoints: [...plug.device.endpoints, other] }
      return facts({ endpoints: new Map([[plug.endpoint.id, { ...plug, device }]]) })
    }
    expect(draftIsCritical(beside(false), turnOn)).toBe(false)
    expect(draftIsCritical(beside(true), turnOn)).toBe(true)

    const scenes = new Map([['s1', { id: 's1', safetyCritical: true } as SceneDto]])
    const scene = valid({ actions: [item({ type: 'scene' as const, sceneId: 's1' })] })
    expect(draftIsCritical(facts({ scenes }), scene)).toBe(true)
  })

  it('accepts the entries it adds once their blanks are filled', () => {
    expect(
      draftErrors(
        facts(),
        valid({
          triggers: [item(newTrigger('time'))],
          conditions: [item({ negate: false, condition: newCondition('time') })],
          actions: [item(newAction('delay'))],
        }),
      ),
    ).toEqual({})
  })
})

describe("the server's errors", () => {
  it('lands on the entry of the form', () => {
    expect(
      toDraftErrors([
        ['definition.triggers[1].at', 'automations.invalid_time'],
        ['definition.condition.conditions[2].condition.is', 'automations.required'],
        ['definition.condition.is', 'automations.required'],
        ['definition.actions[0].arguments.level', 'commands.argument_out_of_range'],
        ['definition.actions[0].arguments.level', 'commands.argument_out_of_range'],
        ['commands[3]', 'automations.reference_missing'],
        ['Name', 'validation.required'],
      ]),
    ).toEqual({
      'triggers[1]': ['automations.invalid_time'],
      'conditions[2]': ['automations.required'],
      'conditions[0]': ['automations.required'],
      'actions[0]': ['commands.argument_out_of_range'],
      'commands[3]': ['automations.reference_missing'],
      name: ['validation.required'],
    })
  })
})

describe('moving', () => {
  it('moves one entry and leaves the ends alone', () => {
    expect(moved(['a', 'b', 'c'], 0, 1)).toEqual(['b', 'a', 'c'])
    expect(moved(['a', 'b', 'c'], 2, 1)).toEqual(['a', 'c', 'b'])
    expect(moved(['a', 'b'], 0, -1)).toEqual(['a', 'b'])
  })
})

describe('templates', () => {
  const text = (key: string) => key

  it('turns on the first light at sunset', () => {
    const draft = draftFromTemplate('sunset-lights', facts(), text)
    expect(draftErrors(facts(), draft)).toEqual({})
    expect(toRequest(draft, null).definition).toMatchObject({
      triggers: [{ type: 'sun', event: 'sunset', offsetMinutes: 0 }],
      actions: [{ type: 'command', endpointId: 'e-light', command: 'turnOn' }],
    })
  })

  it('watches a door for ten minutes', () => {
    const draft = draftFromTemplate('door-left-open', facts(), text)
    expect(draftErrors(facts(), draft)).toEqual({})
    expect(draft.triggers[0]!.value).toMatchObject({
      endpointId: 'e-contact',
      to: bool(true),
      forSeconds: 600,
    })
  })

  it('leaves the device open when the home has none that fits', () => {
    const draft = draftFromTemplate('washer-finished', facts(), text)
    expect(draftErrors(facts(), draft)).toEqual({ 'triggers[0]': ['automations.required'] })
  })

  it('watches the washer when there is one', () => {
    const [device] = basicHome()
    const endpoint = {
      ...device!.endpoints[0]!,
      id: 'e-washer',
      capabilities: [
        {
          ...device!.endpoints[0]!.capabilities[0]!,
          capabilityId: 'applianceCycle',
          attributes: [
            {
              ...device!.endpoints[0]!.capabilities[0]!.attributes[0]!,
              key: 'machineState',
              value: str('running'),
            },
          ],
        },
      ],
    }
    const washer = { ...device!, deviceClass: 'washer', endpoints: [endpoint] }
    const home = facts({ endpoints: new Map([['e-washer', { device: washer, endpoint }]]) })
    expect(draftFromTemplate('washer-finished', home, text).triggers[0]!.value).toMatchObject({
      endpointId: 'e-washer',
      capabilityId: 'applianceCycle',
      attribute: 'machineState',
      to: str('finished'),
    })
  })
})
