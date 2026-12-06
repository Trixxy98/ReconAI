import { useCallback, useEffect, useState, type DependencyList } from 'react'

interface Settled<T> {
  key: string
  data: T | null
  error: string | null
}

/**
 * Runs `fetcher` on mount and whenever `deps` change; `reload()` re-runs it on demand.
 * `deps` must be primitives (they are compared by value). While a new request is in flight the previous
 * data stays available, so tables can dim instead of flashing empty.
 */
export function useApi<T>(fetcher: () => Promise<T>, deps: DependencyList = []) {
  const [tick, setTick] = useState(0)
  const key = JSON.stringify([...deps, tick])
  const [settled, setSettled] = useState<Settled<T> | null>(null)

  useEffect(() => {
    let cancelled = false
    fetcher()
      .then((data) => !cancelled && setSettled({ key, data, error: null }))
      .catch((e: Error) => !cancelled && setSettled((s) => ({ key, data: s?.data ?? null, error: e.message })))
    return () => {
      cancelled = true
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [key])

  const reload = useCallback(() => setTick((t) => t + 1), [])
  const current = settled?.key === key
  return { data: settled?.data ?? null, error: current ? settled.error : null, loading: !current, reload }
}
