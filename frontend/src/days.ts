import type { TimelineItem } from './api'

// Smooth Days' shared pieces (DECISIONS.md 370): dates and times as the timeline sends them (local, with no offset,
// "2026-12-07T18:30:00"), and the groups its filters show or hide.

export const DAYS_BACK = { href: '#/days', label: 'Days' }

const pad = (n: number) => String(n).padStart(2, '0')

/** "2026-12-07" for a date. */
export const isoDay = (t: Date) => `${t.getFullYear()}-${pad(t.getMonth() + 1)}-${pad(t.getDate())}`

/** The day part of a local date-time. */
export const dateOf = (iso: string) => iso.slice(0, 10)

export function addDays(iso: string, n: number) {
  const [y, m, d] = iso.split('-').map(Number)
  return isoDay(new Date(y, m - 1, d + n))
}

/** "Sat, Dec 5". */
export function shortDay(iso: string) {
  const [y, m, d] = iso.split('-').map(Number)
  return new Date(y, m - 1, d).toLocaleDateString('en-US', { weekday: 'short', month: 'short', day: 'numeric' })
}

/** "Today", "Tomorrow", or "Sat, Dec 5". */
export const dayLabel = (iso: string, today: string) => (iso === today ? 'Today' : iso === addDays(today, 1) ? 'Tomorrow' : shortDay(iso))

/** "6:30 PM". */
export function timeText(iso: string) {
  const [h, mi] = iso.slice(11, 16).split(':').map(Number)
  return new Date(2000, 0, 1, h, mi).toLocaleTimeString('en-US', { hour: 'numeric', minute: '2-digit' })
}

/** The last day an item covers. Something ending at midnight doesn't reach into that day. */
export function lastDay(i: TimelineItem) {
  if (!i.end) return dateOf(i.start)
  const end = dateOf(i.end)
  if (i.allDay) return end
  return i.end.slice(11, 16) === '00:00' && end > dateOf(i.start) ? addDays(end, -1) : end
}

/** The time an agenda row shows on one of the item's days. */
export function whenText(i: TimelineItem, day: string) {
  if (i.allDay) return 'All day'
  const first = dateOf(i.start)
  const last = lastDay(i)
  if (first === last) return i.end && i.end !== i.start ? `${timeText(i.start)} – ${timeText(i.end)}` : timeText(i.start)
  if (day === first) return `From ${timeText(i.start)}`
  if (day === last && i.end) return `Until ${timeText(i.end)}`
  return 'All day'
}

export type Group = 'trips' | 'money' | 'pets' | 'events' | 'todos' | 'people'

/** The filters, each with its dot. The dot is never the only sign: each row says what it is. */
export const groups: { key: Group; label: string; dot: string }[] = [
  { key: 'events', label: 'Events', dot: 'bg-chart-4' },
  { key: 'trips', label: 'Trips', dot: 'bg-accent' },
  { key: 'money', label: 'Money', dot: 'bg-good' },
  { key: 'pets', label: 'Pets', dot: 'bg-gold' },
  { key: 'todos', label: 'Quests', dot: 'bg-chart-other' },
  { key: 'people', label: 'People', dot: 'bg-ink-soft' },
]

export function groupOf(i: TimelineItem): Group {
  if (i.source === 'people') return 'people'
  if (i.source === 'pets') return 'pets'
  if (i.source === 'days') return 'events'
  if (i.source === 'quests') return 'todos'
  return i.kind === 'trip' || i.kind === 'commute' || i.kind === 'flight' ? 'trips' : 'money'
}

/** What a row says it is: its group, or for Quests' things, a task, a milestone or a quest's target day. */
export function kindLabel(i: TimelineItem) {
  if (i.source === 'quests') return i.kind === 'todo' ? 'Task' : i.kind === 'milestone' ? 'Milestone' : 'Quest'
  if (i.kind === 'commute') return 'Commute'
  if (i.kind === 'flight') return 'Flight'
  return groups.find((g) => g.key === groupOf(i))!.label.replace(/s$/, '')
}

export const dotOf = (i: TimelineItem) => groups.find((g) => g.key === groupOf(i))!.dot

// Hidden groups are kept on this device, so Days opens the way you left it.
const HIDDEN = 'days.hidden'
export function loadHidden(): Group[] {
  try {
    const v: unknown = JSON.parse(localStorage.getItem(HIDDEN) ?? '[]')
    return Array.isArray(v) ? v.filter((g): g is Group => groups.some((x) => x.key === g)) : []
  } catch {
    return []
  }
}
export const saveHidden = (hidden: Group[]) => localStorage.setItem(HIDDEN, JSON.stringify(hidden))

// ---- The calendar views' ranges (DECISIONS.md 374) ----

export type CalendarView = 'day' | 'week' | 'month'

/** The Sunday a week starts on. */
export function weekStart(iso: string) {
  const [y, m, d] = iso.split('-').map(Number)
  return addDays(iso, -new Date(y, m - 1, d).getDay())
}

export function addMonths(iso: string, n: number) {
  const [y, m] = iso.split('-').map(Number)
  const t = new Date(y, m - 1 + n, 1)
  return `${t.getFullYear()}-${String(t.getMonth() + 1).padStart(2, '0')}-01`
}

/** The days a view shows, and what its header says. */
export function rangeOf(view: CalendarView, focus: string) {
  if (view === 'day') {
    const [y, m, d] = focus.split('-').map(Number)
    return { from: focus, to: focus, label: new Date(y, m - 1, d).toLocaleDateString('en-US', { weekday: 'long', month: 'long', day: 'numeric' }) }
  }
  if (view === 'week') {
    const from = weekStart(focus)
    const to = addDays(from, 6)
    const short = (iso: string) => shortDay(iso).replace(/^\w+, /, '')
    return { from, to, label: `${short(from)} – ${short(to)}` }
  }
  const first = addMonths(focus, 0)
  const [y, m] = first.split('-').map(Number)
  const last = addDays(addMonths(focus, 1), -1)
  return { from: weekStart(first), to: addDays(weekStart(last), 6), label: new Date(y, m - 1, 1).toLocaleDateString('en-US', { month: 'long', year: 'numeric' }) }
}

/** The focus day one step back or ahead. */
export const step = (view: CalendarView, focus: string, n: number) => (view === 'day' ? addDays(focus, n) : view === 'week' ? addDays(focus, 7 * n) : addMonths(focus, n))
