import { useI18n } from 'vue-i18n'
import { useSafetyPromptStore, type StepUpPrompt } from '../components/safety/safetyPrompt'
import { errorCodeOf } from '../lib/problem'

/**
 * Runs a request that may need the person's safety PIN: asks for it once and sends the request again. `undefined` when
 * the person cancels.
 */
export function useStepUp() {
  const safety = useSafetyPromptStore()
  const { t } = useI18n()

  return async function withStepUp<T>(
    request: () => Promise<T>,
    prompt: StepUpPrompt,
  ): Promise<T | undefined> {
    try {
      return await request()
    } catch (error) {
      if (errorCodeOf(error) !== 'safety.step_up_required') throw error
      const granted = await safety.requestStepUp({ confirmLabel: t('safety.dialog.confirm'), ...prompt })
      return granted ? await request() : undefined
    }
  }
}
