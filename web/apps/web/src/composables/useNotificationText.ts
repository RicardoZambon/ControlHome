import type { NotificationDto } from '@controlhome/api-client'
import { useI18n } from 'vue-i18n'

/** What a notification says: the automation's own message, or the app's text for its code. */
export function useNotificationText() {
  const { t, te } = useI18n()
  return ({ message, code }: Pick<NotificationDto, 'message' | 'code'>): string => {
    if (message !== null) return message
    const key = [`notifications.app.${code}`, `errors.${code}`].find((candidate) => te(candidate))
    return t(key ?? 'errors.unknown')
  }
}
