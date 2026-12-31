import { inject, provide, type InjectionKey } from 'vue'
import { useDescribe, type Describe } from './describe'
import { useAutomationHome, type AutomationHome } from './useAutomationHome'

export interface AutomationContext {
  home: AutomationHome
  describe: Describe
}

const key: InjectionKey<AutomationContext> = Symbol('automations')

/** A page's lookups (devices, scenes) and wordings, shared with the components inside it. */
export function provideAutomationContext(): AutomationContext {
  const home = useAutomationHome()
  const context = { home, describe: useDescribe(home) }
  provide(key, context)
  return context
}

export function useAutomationContext(): AutomationContext {
  const context = inject(key)
  if (!context) throw new Error('provideAutomationContext() is missing')
  return context
}
