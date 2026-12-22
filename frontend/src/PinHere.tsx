import { useState } from 'react'
import { flightsApi } from './api'
import { smallBtn } from './ui'

// Pin the hotel where you are (DECISIONS.md 455): the phone's location, asked for once by the phone itself, saved as the
// hotel's spot on the map. On the hotel's page and with the van time after you land.

export function PinHereButton({ overnightId, onPinned, label = 'Pin Hotel Here' }: { overnightId: string; onPinned: () => void; label?: string }) {
  const [state, setState] = useState<'idle' | 'busy' | 'done'>('idle')
  const [problem, setProblem] = useState<string | null>(null)

  function pin() {
    setProblem(null)
    if (!navigator.geolocation) {
      setProblem("This phone can't share its location.")
      return
    }
    setState('busy')
    navigator.geolocation.getCurrentPosition(
      async (p) => {
        try {
          await flightsApi.pinOvernight(overnightId, +p.coords.latitude.toFixed(5), +p.coords.longitude.toFixed(5))
          setState('done')
          onPinned()
        } catch (e) {
          setState('idle')
          setProblem(e instanceof Error ? e.message : 'It could not be saved.')
        }
      },
      () => {
        setState('idle')
        setProblem('Location is off for this app. Turn it on in the phone’s settings, or tap the map instead.')
      },
      { enableHighAccuracy: true, timeout: 15_000, maximumAge: 60_000 },
    )
  }

  return (
    <>
      <button type="button" className={smallBtn} onClick={pin} disabled={state === 'busy'}>
        {state === 'busy' ? 'Finding you…' : state === 'done' ? 'Pinned' : label}
      </button>
      {problem && <span className="block w-full text-xs text-danger">{problem}</span>}
    </>
  )
}
