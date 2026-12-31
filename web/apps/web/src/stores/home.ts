import { getHome, type HomeDto } from '@controlhome/api-client'
import { defineStore } from 'pinia'
import { ref } from 'vue'
import { unwrap } from '../lib/problem'

/** The home's settings (`GET /api/home`), shared by the shell and the dashboard. */
export const useHomeStore = defineStore('home', () => {
  const home = ref<HomeDto | null>(null)
  const loading = ref(false)
  const error = ref<unknown>(null)
  let pending: Promise<void> | undefined
  /** Something changed after the request was sent, so its answer may be old: ask again. */
  let again = false

  async function load(force = false): Promise<void> {
    if (home.value && !force) return
    if (pending && force) again = true
    pending ??= (async () => {
      loading.value = true
      error.value = null
      try {
        let answer: HomeDto
        do {
          again = false
          answer = unwrap(await getHome())
        } while (again)
        home.value = answer
      } catch (failure) {
        error.value = failure
      } finally {
        loading.value = false
        pending = undefined
      }
    })()
    await pending
  }

  function reset(): void {
    home.value = null
    error.value = null
  }

  return { home, loading, error, load, reset }
})
