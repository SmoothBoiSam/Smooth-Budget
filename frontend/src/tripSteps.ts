import type { FlightLeg, TripDay } from './api'

// The trip progress line's steps (DECISIONS.md 453): when each part of a trip starts and ends, and what a step's element
// carries for the rail.

const MIN = 60_000

/** A schedule day and time ("2026-12-25", "13:00") on this phone's clock. */
export const when = (date: string, hhmm: string) => Date.parse(`${date}T${hhmm.slice(0, 5)}:00`)

/** When a flight leaves and arrives: as flown when the data has it, else as scheduled (an arrival past midnight is the next day). */
export function legTimes(date: string, l: FlightLeg) {
  const start = when(date, l.flown?.out ?? l.departure)
  let end = when(date, l.flown?.in ?? l.arrival)
  if (end < start) end += 24 * 60 * MIN
  return { start, end }
}

/** When a day's duty ends: its release, the next day when it's earlier than the report. */
export function releaseOf(d: TripDay) {
  const report = when(d.date, d.report)
  const release = when(d.date, d.release)
  return release < report ? release + 24 * 60 * MIN : release
}

/** The props a step's element carries for the rail: where it is, whether it's done, and whether you're waiting for it (a turn). */
export const step = (done: boolean, wait = false) => ({ 'data-step': '', 'data-done': done ? '1' : '0', ...(wait ? { 'data-wait': '1' } : {}) })
