import { useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { step } from './tripSteps'
import { Caret } from './ui'
import { TitleShown } from './titleShown'

// A trip's progress (DECISIONS.md 453): a dotted line down the right of the trip page, a dot for each step (the commute,
// each flight, each overnight, the commute home), and a plane facing down where you are now. Behind the plane the line and
// the dots are solid green; a step that's done fades, and a section that's done folds to one line you can open again.

/**
 * A section of the trip that can be done: faded when it is, and folded to one line (its title and a caret) until you open
 * it again. The folded line is the section's one step on the rail.
 */
export function Foldable({ done, title, children }: { done: boolean; title: string; children: ReactNode }) {
  const [open, setOpen] = useState(false)
  if (!done) return <>{children}</>
  return (
    // Folded, it's a thin line; open, its title is the section's (the section doesn't repeat it). Folded lines sit close
    // to each other, but keep the full gap under a section that's open.
    <div className={open ? 'mt-8' : 'fold-shut mt-8 first:mt-1 [.fold-shut+&]:mt-1'}>
      <button
        type="button"
        onClick={() => setOpen(!open)}
        aria-expanded={open}
        className={`sec flex w-full items-center gap-1 px-1 text-left font-bold opacity-50 ${open ? 'text-base' : 'pt-2! pb-1 text-sm'}`}
        {...(open ? {} : step(true))}
      >
        <Caret open={open} />
        <span className="min-w-0 flex-1 truncate">{title}</span>
      </button>
      {open && (
        <div className="mt-3 opacity-50">
          <TitleShown.Provider value>{children}</TitleShown.Provider>
        </div>
      )}
    </div>
  )
}

type Spot = { y: number; done: boolean; wait: boolean }

/** The rail itself: reads the steps on the page (anything carrying step()) and draws the line, the dots and the plane. */
export function TripRail({ children, now }: { children: ReactNode; now: number }) {
  const box = useRef<HTMLDivElement>(null)
  const [spots, setSpots] = useState<Spot[]>([])
  useLayoutEffect(() => {
    const el = box.current
    if (!el) return
    const measure = () => {
      const top = el.getBoundingClientRect().top
      const found: Spot[] = []
      el.querySelectorAll<HTMLElement>('[data-step]').forEach((s) => {
        const r = s.getBoundingClientRect()
        if (r.height === 0) return // a section with nothing in it (no commute set up)
        found.push({ y: Math.round(r.top - top + r.height / 2), done: s.dataset.done === '1', wait: s.dataset.wait === '1' })
      })
      setSpots((old) => (JSON.stringify(old) === JSON.stringify(found) ? old : found))
    }
    measure()
    const watch = new ResizeObserver(measure)
    watch.observe(el)
    // Sections that load on their own (the commute) change the height under the observer; check again shortly too.
    const later = window.setTimeout(measure, 1500)
    return () => {
      watch.disconnect()
      window.clearTimeout(later)
    }
  }, [now, children])

  // Where you are: the first step not done; waiting for it (a turn), half way from the one before.
  const i = spots.findIndex((s) => !s.done)
  const at = spots.length === 0 ? null : i === -1 ? spots[spots.length - 1].y : spots[i].wait && i > 0 ? (spots[i - 1].y + spots[i].y) / 2 : spots[i].y
  const first = spots[0]?.y ?? 0
  const last = spots[spots.length - 1]?.y ?? 0
  return (
    <div ref={box} className="relative pr-7">
      {children}
      {spots.length > 1 && at != null && (
        <svg aria-hidden className="pointer-events-none absolute top-0 right-0 h-full w-6 overflow-visible">
          <line x1={12} x2={12} y1={first} y2={last} className="stroke-ink-faint" strokeWidth={2} strokeDasharray="2 5" strokeLinecap="round" />
          <line x1={12} x2={12} y1={first} y2={at} className="stroke-good" strokeWidth={2.5} strokeLinecap="round" />
          {/* A dot under the plane is left out, so the plane sits clean on its step. */}
          {spots.map((s, k) =>
            Math.abs(s.y - at) < 11 ? null : (
              <circle key={k} cx={12} cy={s.y} r={4} className={s.done ? 'fill-good' : 'fill-surface stroke-ink-faint'} strokeWidth={2} />
            ),
          )}
          {/* The plane, facing down the trip. */}
          <g transform={`translate(12 ${at}) rotate(180) scale(1.15) translate(-12 -12)`}>
            <path
              d="M12 2c.8 0 1.4.7 1.4 1.6v5.3l7.6 4.6v2l-7.6-2.4v4.6l2.2 1.7v1.6L12 20l-3.6 1v-1.6l2.2-1.7v-4.6L3 15.5v-2l7.6-4.6V3.6C10.6 2.7 11.2 2 12 2z"
              className="fill-good stroke-surface"
              strokeWidth={0.75}
            />
          </g>
        </svg>
      )}
    </div>
  )
}
