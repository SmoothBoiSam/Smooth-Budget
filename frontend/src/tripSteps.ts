import type { FlightLeg, TripDay } from './api'

// The trip progress line's steps (DECISIONS.md 453): when each part of a trip starts and ends, and what a step's element
// carries for the rail.

const MIN = 60_000

/** A schedule day and time ("2026-12-25", "13:00") on this phone's clock. */
export const when = (date: string, hhmm: string) => Date.parse(`${date}T${hhmm.slice(0, 5)}:00`)

const mins = (hhmm: string) => Number(hhmm.slice(0, 2)) * 60 + Number(hhmm.slice(3, 5))
/** How far a time as flown is from the scheduled one, both local at the same airport: within 12 hours either way. */
const shift = (scheduled: string, flown: string) => ((((mins(flown) - mins(scheduled)) % 1440) + 2160) % 1440) - 720

/**
 * When a flight leaves and arrives: as flown when the data has it, else as scheduled. The schedule's times are local at
 * each airport, so they come from the server as instants; the phone's own time zone never enters into it. A flight is
 * done once it touches down (DECISIONS.md 465), so an early landing moves the progress line on before the gate.
 */
export function legTimes(date: string, l: FlightLeg) {
  const landed = l.flown?.in ?? l.flown?.on
  if (l.departureUtc && l.arrivalUtc) {
    const start = Date.parse(l.departureUtc) + (l.flown?.out ? shift(l.departure, l.flown.out) * MIN : 0)
    const end = Date.parse(l.arrivalUtc) + (landed ? shift(l.arrival, landed) * MIN : 0)
    return { start, end }
  }
  const start = when(date, l.flown?.out ?? l.departure)
  let end = when(date, landed ?? l.arrival)
  if (end < start) end += 24 * 60 * MIN
  return { start, end }
}

/** When a day's duty starts: its report, where the first flight leaves. */
export const reportOf = (d: TripDay) => (d.reportUtc ? Date.parse(d.reportUtc) : when(d.date, d.report))

/** When a day's duty ends: its release, the next day when it's earlier than the report. */
export function releaseOf(d: TripDay) {
  if (d.releaseUtc) return Date.parse(d.releaseUtc)
  const report = when(d.date, d.report)
  const release = when(d.date, d.release)
  return release < report ? release + 24 * 60 * MIN : release
}

/**
 * The props a step's element carries for the rail: where it is, whether it's done, whether you're waiting for it (a turn),
 * and its kind, for its icon (DECISIONS.md 466).
 */
export const step = (done: boolean, wait = false, kind: 'commute' | 'flight' | 'overnight' = 'flight') => ({
  'data-step': '',
  'data-done': done ? '1' : '0',
  'data-kind': kind,
  ...(wait ? { 'data-wait': '1' } : {}),
})
