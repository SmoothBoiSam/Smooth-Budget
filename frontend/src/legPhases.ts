// The live flight (Smooth Life plan 5.4, L8; DECISIONS.md 413–414): the phase timers worked out from the leg's times, and
// the briefings the phone keeps so the flight's screen works without wifi.
import { useEffect, useState } from 'react'
import { flightsApi, type LegLive, type NextFlight, type PlanePosition, type Timing } from './api'
import { saved } from './offline'

export type PhaseId = 'taxiOut' | 'climb' | 'cruise' | 'descent' | 'taxiIn'
export type Phase = { id: PhaseId; title: string; start: number; end: number }

const MIN = 60_000
const at = (iso: string | null | undefined) => (iso ? Date.parse(iso) : null)

/**
 * The flight's phases, in order, from departure (DECISIONS.md 471: no boarding, which no data can tell). With live data
 * they follow the real out and off times and the expected landing; without, they run from the schedule and the leg's own
 * times (taxi, climb and descent worked out on the server). Only live data moves them (L13): there's nothing to tap.
 */
export function phasesOf(l: LegLive, t: Timing): Phase[] {
  const x = l.times
  const liveOff = x.offKind === 'actual'
  const out = at(x.out)!
  const plannedOff = at(x.off) ?? at(x.out)! + t.taxiOut * MIN
  let off: number
  if (liveOff) off = at(x.off)!
  else if (x.offKind) off = plannedOff
  else off = out + t.taxiOut * MIN
  // The landing: the data's, else the arrival less taxi in, moved by however late it left.
  const plannedOn = at(x.on) ?? at(x.in)! - t.taxiIn * MIN
  const knownOn = x.onKind != null
  const on = knownOn ? plannedOn : plannedOn + Math.max(0, off - plannedOff)
  const inAt = x.inKind === 'actual' ? at(x.in)! : Math.max(on + t.taxiIn * MIN, x.inKind === 'expected' ? at(x.in)! : 0)
  const climbEnd = Math.min(off + t.climb * MIN, on)
  const descentStart = Math.max(climbEnd, on - t.descent * MIN)
  return [
    { id: 'taxiOut', title: 'Taxi out', start: out, end: Math.max(out, off) },
    { id: 'climb', title: 'Takeoff and climb', start: off, end: climbEnd },
    { id: 'cruise', title: 'Cruise', start: climbEnd, end: descentStart },
    { id: 'descent', title: 'Descent', start: descentStart, end: on },
    { id: 'taxiIn', title: 'Landing and taxi in', start: on, end: inAt },
  ]
}

/** The phase now, or "before" departure, or "done" at the gate. */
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

// ---------------------------------------------------------------- the live flight, one picture (L13, DECISIONS.md 440)

/**
 * The flight's steps, from departure to the gate: taxi out, the eight flight attendants use in the air, and taxi in. Each
 * also names the timer phase it falls in.
 */
export type StepId = 'taxiOut' | 'takeoff' | 'climbLow' | 'climbHigh' | 'cruise' | 'descent' | 'landing' | 'taxiIn'
export const STEP: Record<StepId, { title: string; phase: PhaseId }> = {
  taxiOut: { title: 'Taxi out', phase: 'taxiOut' },
  takeoff: { title: 'Takeoff', phase: 'climb' },
  climbLow: { title: 'Climb out · below 10,000', phase: 'climb' },
  climbHigh: { title: 'Climb out · above 10,000', phase: 'climb' },
  cruise: { title: 'Cruise', phase: 'cruise' },
  descent: { title: 'Descent', phase: 'descent' },
  landing: { title: 'Landing', phase: 'descent' },
  taxiIn: { title: 'Taxi in', phase: 'taxiIn' },
}

export type LiveFlight = {
  /** Where the flight is now; before departure, or done at the gate. */
  step: StepId | 'before' | 'done'
  /** The next step and about when it starts, from the live altitude and climb when there are some, else the timers. */
  next: { title: string; at: number } | null
  phases: Phase[]
  /** How high it is now, from the plane or its trail, when that's known. */
  feet: number | null
  /** How far along from takeoff (0) to landing (1), while it flies. */
  along: number | null
  /** The plane is seen in the air right now. */
  airborne: boolean
  /** In the air with no fresh position: where it is (along, and the plane on the map) is a guess from the times (DECISIONS.md 465). */
  estimated: boolean
}

const FRESH_POS_MS = 3 * MIN
const ORDER: LegLive['phase'][] = ['before', 'out', 'air', 'landed', 'in']
/** Seen in the air: not marked on the ground, and faster than a taxi. */
export const isAirborne = (p: PlanePosition | null, now: number) =>
  !!p && p.source !== 'trail' && now - Date.parse(p.seenUtc) < FRESH_POS_MS && !p.onGround && (p.speedKnots ?? 0) > 70

/**
 * The live flight as one picture (L13): the step it's in, the next one and when, how high and how far along. The map, the
 * phase card and the altitude graph all read this, so they move together. The plane's altitude and climb, when the feed
 * has them, decide the step in the air; without them, the timers do.
 *
 * `assume` (offline, or the data hasn't come in yet): the clock moves the flight on from the last update, so the phase
 * keeps going through takeoff, cruise and landing by the expected times (DECISIONS.md 465). It does the same whenever there's
 * no fresh position (DECISIONS.md 474). Between positions the altitude is carried on at the last climb or descent rate, so
 * the countdown keeps falling and the step changes on its own (climb to cruise, descent to landing).
 */
export function liveFlight(l: LegLive, t: Timing, pos: PlanePosition | null, now: number, cruiseFeet?: number | null, assume = false): LiveFlight {
  const phases = phasesOf(l, t)
  const P = (id: PhaseId) => phases.find((p) => p.id === id)!
  const off = P('climb').start
  const on = P('taxiIn').start
  const gate = P('taxiIn').end
  const descentAt = P('descent').start
  // The server's latest phase: the position's when it's further along (it saw a takeoff or landing first); with `assume`,
  // the clock's when that's further along still.
  const known = pos?.phase && ORDER.indexOf(pos.phase) > ORDER.indexOf(l.phase) ? pos.phase : l.phase
  const byClock: LegLive['phase'] = now >= gate ? 'in' : now >= on ? 'landed' : now >= off ? 'air' : now >= P('taxiOut').start ? 'out' : 'before'
  const fresh = !!pos && pos.source !== 'trail' && now - Date.parse(pos.seenUtc) < FRESH_POS_MS
  const predict = assume || !fresh
  const phase = predict && !l.cancelled && ORDER.indexOf(byClock) > ORDER.indexOf(known) ? byClock : known
  // Only once this flight has left the gate: before that, the tail is flying the one before it.
  const airborne = (phase === 'out' || phase === 'air') && isAirborne(pos, now)
  const trailFeet = pos?.trail?.length ? pos.trail[pos.trail.length - 1].feet : null
  const seenFeet = airborne ? (pos!.altitudeFeet ?? trailFeet) : phase === 'air' ? (pos?.altitudeFeet ?? trailFeet) : null
  const rate = airborne ? (pos!.climbFpm ?? null) : null
  // Carried on from when it was seen at its rate, never past cruise or below the ground.
  const feet =
    seenFeet != null && rate != null
      ? Math.round(Math.max(0, Math.min(rate > 0 && cruiseFeet ? Math.max(cruiseFeet, seenFeet) : 60_000, seenFeet + (rate * (now - Date.parse(pos!.seenUtc))) / MIN)))
      : seenFeet
  const inAir = airborne || phase === 'air'
  const landed = phase === 'landed' || (fresh && !airborne && phase === 'air' && now > off + 5 * MIN)

  let step: LiveFlight['step']
  if (phase === 'in' || (!inAir && !landed && now >= gate && phase !== 'before' && phase !== 'out')) step = 'done'
  else if (landed) step = 'taxiIn'
  else if (inAir) {
    const sinceOff = now - Math.min(off, now)
    if (rate != null && rate < -300) step = now >= on - 4 * MIN || (feet != null && feet < 4000) ? 'landing' : 'descent'
    else if (rate != null && rate > 300)
      step = sinceOff < 1.5 * MIN ? 'takeoff' : feet != null && cruiseFeet && feet >= cruiseFeet - 300 ? 'cruise' : feet != null && feet < 10_000 ? 'climbLow' : 'climbHigh'
    else if (rate != null) step = now >= descentAt ? 'descent' : feet != null && feet < 10_000 && sinceOff < 15 * MIN ? 'climbLow' : 'cruise'
    // No climb rate: the timers, with the altitude for which side of 10,000.
    else if (now < off + MIN) step = 'takeoff'
    else if (now < P('climb').end) step = feet != null ? (feet < 10_000 ? 'climbLow' : 'climbHigh') : now < off + 6 * MIN ? 'climbLow' : 'climbHigh'
    else if (now < descentAt) step = 'cruise'
    else step = now >= on - 4 * MIN ? 'landing' : 'descent'
  } else if (phase === 'out' || (now >= P('taxiOut').start && now < off)) step = 'taxiOut'
  else if (now < P('taxiOut').start) step = 'before'
  else step = now >= gate ? 'done' : 'taxiOut'

  const after = (ms: number) => Math.max(now, ms)
  const climbTo = (target: number, fallback: number) => (rate != null && rate > 300 && feet != null && target > feet ? now + ((target - feet) / rate) * MIN : fallback)
  const nextOf = (): LiveFlight['next'] => {
    switch (step) {
      case 'before':
        return { title: 'Departure', at: P('taxiOut').start }
      case 'taxiOut':
        return { title: 'Takeoff', at: after(off) }
      case 'takeoff':
        return { title: STEP.climbLow.title, at: after(off + 1.5 * MIN) }
      case 'climbLow':
        return { title: STEP.climbHigh.title, at: after(climbTo(10_000, off + 6 * MIN)) }
      case 'climbHigh':
        return { title: 'Cruise', at: after(climbTo(cruiseFeet ?? 0, P('climb').end)) }
      case 'cruise':
        return { title: 'Descent', at: after(descentAt) }
      case 'descent':
        return { title: 'Landing', at: after(rate != null && rate < -300 && feet != null && feet > 4000 ? Math.min(now + ((feet - 4000) / -rate) * MIN, on - 4 * MIN) : on - 4 * MIN) }
      case 'landing':
        return { title: 'Taxi in', at: after(on) }
      case 'taxiIn':
        return { title: 'At the gate', at: after(gate) }
      default:
        return null
    }
  }
  const along = inAir && !landed ? Math.max(0, Math.min(1, (now - off) / Math.max(MIN, on - off))) : null
  // A guess while it flies with nothing fresh: no altitude from an old position (the graph uses the plan there).
  const estimated = along != null && !fresh
  return { step, next: nextOf(), phases, feet: estimated ? null : feet, along, airborne, estimated }
}

// ---------------------------------------------------------------- the plane's position, shared

type PosEntry = { pos: PlanePosition | null; listeners: Set<(p: PlanePosition | null) => void>; timer: number | null; asked: number }
const positions = new Map<string, PosEntry>()
const POS_EVERY_MS = 30_000

/** A friend's flight's key for its plane and its kept briefing (DECISIONS.md 465): their friend id and the leg. */
export const friendKey = (friendId: string, legId: string) => `f:${friendId}:${legId}`

function askPosition(id: string) {
  const e = positions.get(id)
  if (!e || (typeof document !== 'undefined' && document.visibilityState !== 'visible')) return
  if (Date.now() - e.asked < 5_000) return
  e.asked = Date.now()
  const [, friend, leg] = id.startsWith('f:') ? id.split(':') : []
  ;(friend ? flightsApi.friendPosition(friend, leg) : flightsApi.position(id))
    .then((p) => {
      e.pos = p ?? null
      e.listeners.forEach((f) => f(e.pos))
    })
    .catch(() => undefined)
}

if (typeof document !== 'undefined') {
  // Back in front, or back online: every flight on screen asks at once, so nothing shows where the plane was minutes ago.
  const again = () => document.visibilityState === 'visible' && positions.forEach((_, id) => askPosition(id))
  document.addEventListener('visibilitychange', again)
  window.addEventListener('pageshow', again)
  window.addEventListener('online', again)
}

/**
 * The plane's position, asked every 30 seconds while the screen is in front and `on`, and at once when the app comes back.
 * Every screen showing the same flight shares one answer.
 */
export function usePlanePosition(id: string | null, on: boolean) {
  const [seen, setSeen] = useState<{ id: string | null; pos: PlanePosition | null }>({ id: null, pos: null })
  useEffect(() => {
    if (!id || !on) return
    let e = positions.get(id)
    if (!e) positions.set(id, (e = { pos: null, listeners: new Set(), timer: null, asked: 0 }))
    const entry = e
    const listen = (pos: PlanePosition | null) => setSeen({ id, pos })
    entry.listeners.add(listen)
    if (entry.timer === null) {
      askPosition(id)
      entry.timer = window.setInterval(() => askPosition(id), POS_EVERY_MS)
    }
    return () => {
      entry.listeners.delete(listen)
      if (entry.listeners.size === 0 && entry.timer !== null) {
        window.clearInterval(entry.timer)
        entry.timer = null
      }
    }
  }, [id, on])
  if (!on || !id) return null
  return seen.id === id ? seen.pos : (positions.get(id)?.pos ?? null)
}

/** Ask for the plane's position now, whatever the last ask was (a pull to refresh). */
export function askPlaneNow(id: string) {
  const e = positions.get(id)
  if (!e) return
  e.asked = 0
  askPosition(id)
}

/**
 * Pull down from the top of the page to refresh (L13): how far it's pulled, for the indicator, and whether it's refreshing.
 * Past 70 px on release, it calls refresh; the page's own scrolling and bounce are left alone.
 */
export function usePullToRefresh(refresh: () => Promise<unknown>) {
  const [pull, setPull] = useState(0)
  const [busy, setBusy] = useState(false)
  useEffect(() => {
    let startY: number | null = null
    let dist = 0
    const down = (e: TouchEvent) => {
      startY = window.scrollY <= 0 && e.touches.length === 1 ? e.touches[0].clientY : null
      dist = 0
    }
    const move = (e: TouchEvent) => {
      if (startY === null) return
      dist = Math.max(0, e.touches[0].clientY - startY)
      setPull(Math.min(110, dist * 0.6))
    }
    const up = () => {
      if (startY !== null && dist * 0.6 >= 70) {
        setBusy(true)
        void refresh().finally(() => setBusy(false))
      }
      startY = null
      dist = 0
      setPull(0)
    }
    window.addEventListener('touchstart', down, { passive: true })
    window.addEventListener('touchmove', move, { passive: true })
    window.addEventListener('touchend', up)
    window.addEventListener('touchcancel', up)
    return () => {
      window.removeEventListener('touchstart', down)
      window.removeEventListener('touchmove', move)
      window.removeEventListener('touchend', up)
      window.removeEventListener('touchcancel', up)
    }
  }, [refresh])
  return { pull, busy }
}

/** A countdown: "4:05" under an hour, "1:04:05" over. */
export function countdown(ms: number) {
  const t = Math.max(0, Math.round(ms / 1000))
  const h = Math.floor(t / 3600)
  const m = Math.floor((t % 3600) / 60)
  const sec = String(t % 60).padStart(2, '0')
  return h > 0 ? `${h}:${String(m).padStart(2, '0')}:${sec}` : `${m}:${sec}`
}

/** The clock for a live screen: ticks every few seconds, and at once when the app comes back to the front. */
export function useNow(everyMs: number) {
  const [now, setNow] = useState(() => Date.now())
  useEffect(() => {
    const tick = () => setNow(Date.now())
    const t = window.setInterval(tick, everyMs)
    const back = () => document.visibilityState === 'visible' && tick()
    document.addEventListener('visibilitychange', back)
    window.addEventListener('pageshow', back)
    return () => {
      window.clearInterval(t)
      document.removeEventListener('visibilitychange', back)
      window.removeEventListener('pageshow', back)
    }
  }, [everyMs])
  return now
}

/** Runs `reload` each time the app comes back to the front or back online (for live screens, however short the time away). */
export function useLiveResume(reload: () => void) {
  useEffect(() => {
    let last = 0
    const go = () => {
      if (document.visibilityState !== 'visible' || Date.now() - last < 5_000) return
      last = Date.now()
      reload()
    }
    document.addEventListener('visibilitychange', go)
    window.addEventListener('pageshow', go)
    window.addEventListener('online', go)
    return () => {
      document.removeEventListener('visibilitychange', go)
      window.removeEventListener('pageshow', go)
      window.removeEventListener('online', go)
    }
  }, [reload])
}
