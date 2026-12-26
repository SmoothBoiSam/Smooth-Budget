import { useLayoutEffect, useRef, useState, type ReactNode } from 'react'
import { step } from './tripSteps'
import { Caret } from './ui'
import { TitleShown } from './titleShown'
import { StepStop } from './stepIcons'

// A trip's progress (DECISIONS.md 453, 466): a dotted line down the right of the trip page with an icon for each step, the
// same as the trip card's (a train for a commute, a plane for each flight, a bed for each overnight). The step you're on is
// green and larger, the line solid green behind it; a step that's done fades, and a section that's done folds to one line
// you can open again.

/**
 * A section of the trip that can be done: faded when it is, and folded to one line (its title and a caret) until you open
 * it again. The folded line is the section's one step on the rail.
 */
export function Foldable({ done, title, kind = 'flight', children }: { done: boolean; title: string; kind?: 'commute' | 'flight' | 'overnight'; children: ReactNode }) {
  const [open, setOpen] = useState(false)
  if (!done) return <>{children}</>
  return (
    // Folded or open, it's spaced like any section (DECISIONS.md 468): the same gap above, the divider, its title. Open, the
    // title is the section's (the section doesn't repeat it).
    <div className="mt-8">
      <button
        type="button"
        onClick={() => setOpen(!open)}
        aria-expanded={open}
        className="sec flex w-full items-center gap-1 px-1 text-left text-base font-bold opacity-50"
        {...(open ? {} : step(true, false, kind))}
      >
        <Caret open={open} />
        <span className="min-w-0 flex-1 truncate">{title}</span>
      </button>
      {open && (
        <div className="mt-2 opacity-50">
          <TitleShown.Provider value>{children}</TitleShown.Provider>
        </div>
      )}
    </div>
  )
}

type Spot = { y: number; done: boolean; kind: 'commute' | 'flight' | 'overnight' }

/** The rail itself: reads the steps on the page (anything carrying step()) and draws the line and each step's icon. */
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
        const kind = s.dataset.kind === 'commute' || s.dataset.kind === 'overnight' ? s.dataset.kind : 'flight'
        found.push({ y: Math.round(r.top - top + r.height / 2), done: s.dataset.done === '1', kind })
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

  // Where you are: the first step not done (during a turn, the next flight), else the last.
  const i = spots.findIndex((s) => !s.done)
  const current = spots.length === 0 ? -1 : i === -1 ? spots.length - 1 : i
  const first = spots[0]?.y ?? 0
  const last = spots[spots.length - 1]?.y ?? 0
  const at = current >= 0 ? spots[current].y : first
  return (
    // The rail's column is wide enough that the step you're on (the larger icon) keeps a clear gap from the content.
    <div ref={box} className="relative pr-12">
      {children}
      {spots.length > 1 && (
        <>
          <svg aria-hidden className="pointer-events-none absolute top-0 right-0 h-full w-8 overflow-visible">
            {/* Dotted only past where you are, so none shows through the green. */}
            <line x1={16} x2={16} y1={at} y2={last} className="stroke-ink-faint" strokeWidth={2} strokeDasharray="2 5" strokeLinecap="round" />
            <line x1={16} x2={16} y1={first} y2={at} className="stroke-good" strokeWidth={2.5} strokeLinecap="round" />
          </svg>
          {spots.map((s, k) => (
            <span key={k} aria-hidden className="pointer-events-none absolute right-0 flex w-8 -translate-y-1/2 justify-center" style={{ top: s.y }}>
              <StepStop kind={s.kind} now={k === current && i !== -1} done={s.done} />
            </span>
          ))}
        </>
      )}
    </div>
  )
}
