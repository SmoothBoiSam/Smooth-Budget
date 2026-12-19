// The live flight (Smooth Life plan 5.4, L8; DECISIONS.md 413–414): the phase timers worked out from the leg's times, and
// the briefings the phone keeps so the flight's screen works without wifi.
import { useEffect } from 'react'
import { flightsApi, type LegLive, type NextFlight, type Timing } from './api'
import { saved, type PhaseSync } from './offline'

export type PhaseId = 'boarding' | 'doors' | 'taxiOut' | 'climb' | 'service' | 'descent' | 'taxiIn'
export type Phase = { id: PhaseId; title: string; start: number; end: number }

const MIN = 60_000
const at = (iso: string | null | undefined) => (iso ? Date.parse(iso) : null)

/**
 * The flight's phases, in order. With live data they follow the real out and off times and the expected landing; without,
 * they run from the schedule, and a tap on "Pushed back" or "Airborne" moves everything after it.
 */
export function phasesOf(l: LegLive, t: Timing, sync: PhaseSync): Phase[] {
  const x = l.times
  const liveOut = x.outKind === 'actual'
  const liveOff = x.offKind === 'actual'
  const out = liveOut ? at(x.out)! : (sync.pushed ?? at(x.out)!)
  const plannedOff = at(x.off) ?? at(x.out)! + t.taxiOut * MIN
  let off: number
  if (liveOff) off = at(x.off)!
  else if (sync.airborne) off = sync.airborne
  else if (x.offKind && !(sync.pushed && !liveOut)) off = plannedOff
  else off = out + t.taxiOut * MIN
  // The landing: the data's, else the arrival less taxi in, moved by however late it left.
  const plannedOn = at(x.on) ?? at(x.in)! - t.taxiIn * MIN
  const knownOn = x.onKind != null
  const on = knownOn ? plannedOn : plannedOn + Math.max(0, off - plannedOff)
  const inAt = x.inKind === 'actual' ? at(x.in)! : Math.max(on + t.taxiIn * MIN, x.inKind === 'expected' ? at(x.in)! : 0)
  const climbEnd = Math.min(off + t.climb * MIN, on)
  const descentStart = Math.max(climbEnd, on - t.descent * MIN)
  return [
    { id: 'boarding', title: 'Boarding', start: out - t.boarding * MIN, end: out - 5 * MIN },
    { id: 'doors', title: 'Doors closed', start: out - 5 * MIN, end: out },
    { id: 'taxiOut', title: 'Taxi out', start: out, end: Math.max(out, off) },
    { id: 'climb', title: 'Takeoff and climb', start: off, end: climbEnd },
    { id: 'service', title: 'Service', start: climbEnd, end: descentStart },
    { id: 'descent', title: 'Descent', start: descentStart, end: on },
    { id: 'taxiIn', title: 'Landing and taxi in', start: on, end: inAt },
  ]
}

/** The phase now, or "before" boarding, or "done" at the gate. */
export function phaseNow(phases: Phase[], now: number): Phase | 'before' | 'done' {
  if (now < phases[0].start) return 'before'
  const p = phases.find((x) => now >= x.start && now < x.end)
  return p ?? (now >= phases[phases.length - 1].end ? 'done' : phases.find((x) => now < x.start) ?? 'done')
}

export const untilText = (ms: number) => {
  const m = Math.max(0, Math.round(ms / MIN))
  return m < 60 ? `${m} min` : `${Math.floor(m / 60)} h ${String(m % 60).padStart(2, '0')} min`
}

/** A time on this phone's clock (it changes zones with you). */
export const clock = (ms: number) => new Date(ms).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', hour12: false })

const FRESH_MS = 15 * MIN

/**
 * Keeps a briefing on the phone for the next flight and the rest of that day's flights (L8): each time Flights opens
 * online, at report and at each sit, any that's older than 15 minutes is fetched again, one at a time.
 */
export function useSaveBriefings(next: NextFlight | null) {
  const legs = next?.leg ? [next.leg, ...next.later.filter((x) => x.date === next.leg!.date)] : []
  const ids = legs.filter((l) => !l.cancelled && l.phase !== 'in').map((l) => l.id).join(',')
  useEffect(() => {
    if (!ids || (typeof navigator !== 'undefined' && !navigator.onLine)) return
    const life = { gone: false }
    void (async () => {
      for (const id of ids.split(',')) {
        if (life.gone) return
        const had = saved.briefing(id)
        if (had && Date.now() - Date.parse(had.savedUtc) < FRESH_MS) continue
        try {
          saved.setBriefing(id, await flightsApi.briefing(id))
        } catch {
          return // offline or signed out: try again next time
        }
      }
    })()
    return () => {
      life.gone = true
    }
  }, [ids])
}

/** The flight's phase in the eight steps flight attendants use, from the timers and, when it's known, the altitude. */
export type FlightStep = 'taxiOut' | 'takeoff' | 'climbLow' | 'climbHigh' | 'cruise' | 'descent' | 'landing' | 'taxiIn'
export const STEP_TEXT: Record<FlightStep, string> = {
  taxiOut: 'Taxi out',
  takeoff: 'Takeoff',
  climbLow: 'Climb out · below 10,000',
  climbHigh: 'Climb out · above 10,000',
  cruise: 'Cruise',
  descent: 'Descent',
  landing: 'Landing',
  taxiIn: 'Taxi in',
}
export function flightStep(l: LegLive, t: Timing, altitude: number | null, now: number): FlightStep | 'before' | 'in' {
  if (l.phase === 'in') return 'in'
  const ph = phasesOf(l, t, saved.sync(l.id))
  const at = (id: string) => ph.find((p) => p.id === id)!
  const taxi = at('taxiOut')
  const climb = at('climb')
  const cruise = at('service')
  const descent = at('descent')
  const taxiIn = at('taxiIn')
  if (l.phase === 'before' && now < taxi.start) return 'before'
  if (l.phase === 'landed' || now >= taxiIn.start) return 'taxiIn'
  if (l.phase === 'out' || now < climb.start) return 'taxiOut'
  if (now < climb.start + MIN) return 'takeoff'
  if (now < climb.end) return altitude != null ? (altitude < 10_000 ? 'climbLow' : 'climbHigh') : now < climb.start + 6 * MIN ? 'climbLow' : 'climbHigh'
  if (now < cruise.end) return 'cruise'
  return now < descent.end - 4 * MIN ? 'descent' : 'landing'
}

