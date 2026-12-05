import { useCallback, useEffect, useLayoutEffect, useRef, useState, type CSSProperties } from 'react'
import { ApiError, lifeApi, type TimelineItem, type TimelinePart } from './api'
import { addDays, addMonths, dateOf, dotOf, groupOf, lastDay, rangeOf, shortDay, step, timeText, weekStart, type CalendarView, type Group } from './days'
import { useResume } from './offline'
import { Dots, ErrorNotice, smallBtn } from './ui'

// Smooth Days' calendar views (Smooth Life plan 5.2, DECISIONS.md 374-375): a day or a week drawn to scale on a time
// grid, and a month with your duty days shaded. A trip is one bar from report to its last arrival, with its flights as
// mini bars inside.

const message = (e: unknown) => (e instanceof Error ? e.message : 'Something went wrong.')

/** Your own trip (not one someone shares with you): the trips that shade duty days and carry flights. */
const isMyTrip = (i: TimelineItem) => i.kind === 'trip' && i.source === 'budget'

/**
 * The calendar fills the screen below where it starts (DECISIONS.md 379): the page doesn't scroll to show the rest of it.
 * The day and week grids scroll their hours inside it, and the month's weeks share its height. Never under 22rem.
 */
function useFill() {
  const ref = useRef<HTMLDivElement>(null)
  const [top, setTop] = useState(0)
  useLayoutEffect(() => {
    const measure = () => {
      const el = ref.current
      if (el) setTop(Math.round(el.getBoundingClientRect().top + window.scrollY))
    }
    const frame = requestAnimationFrame(measure)
    const watch = new ResizeObserver(measure)
    watch.observe(document.body)
    window.addEventListener('resize', measure)
    return () => {
      cancelAnimationFrame(frame)
      watch.disconnect()
      window.removeEventListener('resize', measure)
    }
  }, [])
  const style: CSSProperties | undefined = top ? { height: `max(22rem, calc(100dvh - ${top}px - 2.5rem - env(safe-area-inset-bottom)))` } : { height: '65vh' }
  return { ref, style }
}

/** Minutes from the day's midnight, clamped to the day: something from before starts at 0, something after ends at 1440. */
function minutesInto(day: string, iso: string) {
  const d = dateOf(iso)
  if (d < day) return 0
  if (d > day) return 24 * 60
  const [h, mi] = iso.slice(11, 16).split(':').map(Number)
  return h * 60 + mi
}

const covers = (i: TimelineItem, day: string) => dateOf(i.start) <= day && lastDay(i) >= day
const flightsOn = (i: TimelineItem, day: string) => (i.parts ?? []).filter((p) => dateOf(p.start) === day)
const flightText = (p: TimelinePart) => `${p.deadhead ? 'DH ' : ''}${p.label} ${p.from} → ${p.to}`

/** A trip's flights on one day, for the agenda: one line each, then where it overnights when the trip goes on. */
export function FlightList({ i, day }: { i: TimelineItem; day: string }) {
  const legs = flightsOn(i, day)
  if (legs.length === 0) return null
  return (
    <span className="mt-1.5 block space-y-1">
      {legs.map((p) => (
        <span key={p.start} className={`flex gap-2 text-xs ${p.deadhead ? 'text-ink-soft' : ''}`}>
          <span className="min-w-0 flex-1 truncate font-semibold">{flightText(p)}</span>
          <span className="shrink-0 tabular-nums text-ink-soft">
            {timeText(p.start)} – {timeText(p.end)}
          </span>
        </span>
      ))}
      {lastDay(i) > day && <span className="block text-xs text-ink-soft">Overnight · {legs[legs.length - 1].to}</span>}
    </span>
  )
}

/** The timeline for a view's days, kept fresh. */
function useRange(from: string, to: string, onSignedOut: () => void) {
  const [data, setData] = useState<{ key: string; items: TimelineItem[]; today: string } | null>(null)
  const [error, setError] = useState<string | null>(null)
  const key = `${from}:${to}`
  const load = useCallback(() => {
    lifeApi
      .timeline(from, to)
      .then((t) => {
        setData({ key, items: t.items, today: t.today })
        setError(null)
      })
      .catch((e: unknown) => {
        if (e instanceof ApiError && e.status === 401) return onSignedOut()
        setError(message(e))
      })
  }, [from, to, key, onSignedOut])
  useEffect(load, [load])
  useResume(load)
  // What's showing belongs to this range; a step to the next one shows loading until it's in.
  return { data: data?.key === key ? data : null, error, load }
}

/** Day, week or month, with a header to step through them. */
export function Calendar({
  view,
  focus,
  onFocus,
  onOpenDay,
  hidden,
  onSignedOut,
}: {
  view: CalendarView
  focus: string
  onFocus: (day: string) => void
  onOpenDay: (day: string) => void
  hidden: Group[]
  onSignedOut: () => void
}) {
  const { from, to, label } = rangeOf(view, focus)
  const { data, error, load } = useRange(from, to, onSignedOut)
  const items = data?.items.filter((i) => !hidden.includes(groupOf(i))) ?? []
  const today = data?.today ?? ''
  const unit = view === 'day' ? 'day' : view === 'week' ? 'week' : 'month'
  const { ref: fillRef, style: fillStyle } = useFill()
  return (
    <>
      <div className="mt-5 flex items-center gap-2">
        <button type="button" className={smallBtn} onClick={() => onFocus(step(view, focus, -1))} aria-label={`Previous ${unit}`}>
          ‹
        </button>
        <h2 className="min-w-0 flex-1 truncate text-center text-sm font-semibold">{label}</h2>
        <button type="button" className={smallBtn} onClick={() => onFocus(step(view, focus, 1))} aria-label={`Next ${unit}`}>
          ›
        </button>
        {today && !(today >= from && today <= to) && (
          <button type="button" className={smallBtn} onClick={() => onFocus(today)}>
            Today
          </button>
        )}
      </div>
      {error && <ErrorNotice message={error} onRetry={data ? undefined : load} />}
      <div ref={fillRef} style={fillStyle} className="mt-4 flex flex-col">
        {!data && !error && (
          <div role="status" aria-live="polite" className="neu flex flex-1 items-center justify-center rounded-3xl">
            <span className="sr-only">Loading…</span>
            <Dots />
          </div>
        )}
        {data && view === 'month' && <MonthGrid from={from} to={to} month={addMonths(focus, 0).slice(0, 7)} items={items} today={today} onOpenDay={onOpenDay} />}
        {data && view !== 'month' && (
          <TimeGrid days={view === 'day' ? [from] : Array.from({ length: 7 }, (_, n) => addDays(from, n))} items={items} today={today} onOpenDay={onOpenDay} />
        )}
      </div>
    </>
  )
}

// ---- Day and week: to scale on a time grid ----

type Seg = { i: TimelineItem; top: number; bottom: number; lane: number }

/** One day's timed things as segments, side by side where they overlap. */
function segments(items: TimelineItem[], day: string): { segs: Seg[]; lanes: number } {
  const segs = items
    .filter((i) => !i.allDay && covers(i, day))
    .map((i) => {
      const top = minutesInto(day, i.start)
      const end = i.end ? minutesInto(day, i.end) : top + 30
      return { i, top, bottom: Math.max(end, top + 20), lane: 0 }
    })
    .sort((a, b) => a.top - b.top || b.bottom - a.bottom)
  const ends: number[] = []
  for (const s of segs) {
    const free = ends.findIndex((e) => e <= s.top)
    s.lane = free === -1 ? ends.length : free
    ends[s.lane] = s.bottom
  }
  return { segs, lanes: Math.max(ends.length, 1) }
}

function TimeGrid({ days, items, today, onOpenDay }: { days: string[]; items: TimelineItem[]; today: string; onOpenDay: (day: string) => void }) {
  const one = days.length === 1
  const hour = one ? 48 : 36
  const scroller = useRef<HTMLDivElement>(null)
  // Open on the morning, where most days start.
  useEffect(() => {
    if (scroller.current) scroller.current.scrollTop = 6.5 * hour
  }, [hour])
  const allDay = days.map((d) => items.filter((i) => i.allDay && covers(i, d)))
  const shown = one ? 6 : 3
  return (
    <div className="neu flex min-h-0 flex-1 flex-col overflow-hidden rounded-3xl">
      {/* Day names (a week's open each day) and the all-day things above the grid. */}
      <div className="flex border-b border-ink/[0.07]">
        <span className="w-10 shrink-0" />
        {days.map((d, n) => (
          <div key={d} className="min-w-0 flex-1 border-l border-ink/[0.07] px-0.5 pb-1.5 pt-2">
            {!one && (
              <button type="button" onClick={() => onOpenDay(d)} className="mb-1 block w-full text-center" aria-label={`Open ${shortDay(d)}`}>
                <span className="block text-[10px] font-semibold text-ink-soft">{shortDay(d).slice(0, 3)}</span>
                <span className={`mx-auto mt-0.5 flex size-6 items-center justify-center rounded-full text-xs font-semibold ${d === today ? 'bg-primary text-primary-ink' : ''}`}>
                  {Number(d.slice(8))}
                </span>
              </button>
            )}
            <ul className="space-y-0.5">
              {allDay[n].slice(0, shown).map((i) => (
                <li key={`${i.source}:${i.sourceId}`}>
                  <a href={i.link} className="flex items-center gap-1 rounded-md bg-ink/[0.06] px-1 py-0.5 text-[10px] font-semibold leading-tight" title={i.title}>
                    <span aria-hidden className={`size-1.5 shrink-0 rounded-full ${dotOf(i)}`} />
                    <span className="truncate">{i.title}</span>
                  </a>
                </li>
              ))}
              {allDay[n].length > shown && (
                <li>
                  <button type="button" onClick={() => onOpenDay(d)} className="w-full px-1 text-left text-[10px] font-semibold text-ink-soft">
                    +{allDay[n].length - shown} more
                  </button>
                </li>
              )}
            </ul>
          </div>
        ))}
      </div>
      <div ref={scroller} className="min-h-0 flex-1 overflow-y-auto">
        <div className="relative flex" style={{ height: 24 * hour }}>
          {/* Hours down the side, with a faint line across each. */}
          <div className="relative w-10 shrink-0" aria-hidden>
            {Array.from({ length: 23 }, (_, h) => (
              <span key={h} className="absolute right-1 -translate-y-1/2 text-[10px] tabular-nums text-ink-faint" style={{ top: (h + 1) * hour }}>
                {timeText(`2000-01-01T${String(h + 1).padStart(2, '0')}:00`).replace(':00', '')}
              </span>
            ))}
          </div>
          {Array.from({ length: 23 }, (_, h) => (
            <span key={h} aria-hidden className="pointer-events-none absolute left-10 right-0 border-t border-ink/[0.06]" style={{ top: (h + 1) * hour }} />
          ))}
          {days.map((d) => {
            const { segs, lanes } = segments(items, d)
            return (
              <div key={d} className="relative min-w-0 flex-1 border-l border-ink/[0.07]">
                {segs.map((s) => (
                  <Block key={`${s.i.source}:${s.i.sourceId}`} s={s} lanes={lanes} day={d} hour={hour} wide={one} />
                ))}
              </div>
            )
          })}
        </div>
      </div>
    </div>
  )
}

/** One timed thing on the grid. A trip is a tinted bar with each flight as a mini bar inside, at its own times. */
function Block({ s, lanes, day, hour, wide }: { s: Seg; lanes: number; day: string; hour: number; wide: boolean }) {
  const px = (min: number) => (min / 60) * hour
  const box = { top: px(s.top), height: Math.max(px(s.bottom - s.top), 16), left: `${(s.lane / lanes) * 100}%`, width: `${100 / lanes}%` }
  const i = s.i
  if (isMyTrip(i)) {
    const legs = flightsOn(i, day)
    const last = legs[legs.length - 1]
    const night = lastDay(i) > day && last ? minutesInto(day, last.end) : null
    return (
      <a href={i.link} className="absolute p-px" style={box} aria-label={`${i.title}${legs.length ? `, ${legs.length} ${legs.length === 1 ? 'flight' : 'flights'} this day` : ''}`}>
        <span className="relative block h-full overflow-hidden rounded-lg border border-accent/40 bg-accent/10">
          {legs.length === 0 || minutesInto(day, legs[0].start) - s.top >= 30 ? (
            <span className="block truncate px-1 pt-0.5 text-[10px] font-semibold text-accent">{i.title.replace(/^Trip /, '')}</span>
          ) : null}
          {legs.map((p) => {
            const top = px(minutesInto(day, p.start) - s.top)
            const height = Math.max(px(minutesInto(day, p.end) - minutesInto(day, p.start)), 14)
            return (
              <span
                key={p.start}
                className={`absolute inset-x-0.5 overflow-hidden rounded-md px-1 text-[10px] font-semibold leading-tight text-accent-ink ${p.deadhead ? 'bg-accent/45' : 'bg-accent'}`}
                style={{ top, height }}
              >
                <span className="block truncate">{wide ? flightText(p) : `${p.deadhead ? 'DH ' : ''}${p.label}`}</span>
                {wide && height >= 26 && (
                  <span className="block truncate font-normal opacity-90">
                    {timeText(p.start)} – {timeText(p.end)}
                  </span>
                )}
              </span>
            )
          })}
          {night !== null && (
            <span className="absolute inset-x-1 truncate text-[10px] font-semibold text-accent" style={{ top: px(night - s.top) + 3 }}>
              {wide ? `Overnight · ${last!.to}` : last!.to}
            </span>
          )}
        </span>
      </a>
    )
  }
  return (
    <a href={i.link} className="absolute p-px" style={box} title={i.title}>
      <span className="flex h-full overflow-hidden rounded-lg bg-ink/[0.07]">
        <span aria-hidden className={`w-1 shrink-0 ${dotOf(i)}`} />
        <span className="min-w-0 flex-1 px-1 py-0.5 text-[10px] font-semibold leading-tight">
          <span className="block truncate">{i.title}</span>
          {wide && box.height >= 30 && <span className="block truncate font-normal text-ink-soft">{[timeText(i.start), i.sharedBy, i.detail].filter(Boolean).join(' · ')}</span>}
        </span>
      </span>
    </a>
  )
}

// ---- Month ----

/** A month, Sunday to Saturday. Your duty days are shaded; a trip shows on each of its days with that day's flights. */
function MonthGrid({ from, to, month, items, today, onOpenDay }: { from: string; to: string; month: string; items: TimelineItem[]; today: string; onOpenDay: (day: string) => void }) {
  const days: string[] = []
  for (let d = from; d <= to; d = addDays(d, 1)) days.push(d)
  return (
    <div className="neu flex min-h-0 flex-1 flex-col overflow-hidden rounded-3xl p-2">
      <div className="grid grid-cols-7 text-center text-[10px] font-semibold text-ink-soft" aria-hidden>
        {['S', 'M', 'T', 'W', 'T', 'F', 'S'].map((w, n) => (
          <span key={n} className="py-1">
            {w}
          </span>
        ))}
      </div>
      <div className="grid min-h-0 flex-1 auto-rows-fr grid-cols-7 gap-0.5">
        {days.map((d) => {
          const here = items.filter((i) => covers(i, d))
          const trips = here.filter(isMyTrip)
          const rest = here.filter((i) => !isMyTrip(i))
          const duty = trips.length > 0
          const inMonth = d.startsWith(month)
          const words = [
            shortDay(d),
            duty ? 'duty day' : null,
            ...trips.map((t) => `${t.title}, ${flightsOn(t, d).length} legs`),
            rest.length ? `${rest.length} more` : null,
          ].filter(Boolean)
          return (
            <button
              key={d}
              type="button"
              onClick={() => onOpenDay(d)}
              aria-label={words.join(', ')}
              className={`flex min-h-12 min-w-0 flex-col items-stretch overflow-hidden rounded-lg p-0.5 text-left ${duty ? 'bg-accent/10' : ''} ${inMonth ? '' : 'opacity-45'}`}
            >
              <span
                className={`mx-auto flex size-5 items-center justify-center rounded-full text-[11px] font-semibold tabular-nums ${d === today ? 'bg-primary text-primary-ink' : ''}`}
              >
                {Number(d.slice(8))}
              </span>
              {trips.map((t) => {
                const legs = flightsOn(t, d).length
                const first = dateOf(t.start) === d || d === weekStart(d)
                return (
                  <span key={t.sourceId} className="mt-0.5 block truncate rounded bg-accent px-0.5 text-[9px] font-semibold leading-[14px] text-accent-ink">
                    {first && <span className="block truncate">{t.title.replace(/^Trip /, '')}</span>}
                    <span className={`block truncate ${first ? 'font-normal' : ''}`}>{legs ? `${legs} ${legs === 1 ? 'leg' : 'legs'}` : 'No flights'}</span>
                  </span>
                )
              })}
              {rest.slice(0, 2).map((i) => (
                <span key={`${i.source}:${i.sourceId}`} className="mt-0.5 flex min-w-0 items-center gap-0.5 text-[9px] leading-tight">
                  <span aria-hidden className={`size-1.5 shrink-0 rounded-full ${dotOf(i)}`} />
                  <span className="truncate">{i.title}</span>
                </span>
              ))}
              {rest.length > 2 && <span className="mt-0.5 block text-[9px] font-semibold text-ink-soft">+{rest.length - 2}</span>}
            </button>
          )
        })}
      </div>
      <p className="mt-2 flex items-center gap-1.5 px-1 text-[10px] text-ink-soft">
        <span aria-hidden className="size-2.5 rounded-sm bg-accent/20" /> Shaded: a duty day
      </p>
    </div>
  )
}
