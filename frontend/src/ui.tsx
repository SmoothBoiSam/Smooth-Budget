// The app's building blocks (DECISIONS.md 187, 444). Every screen is made of these, so sections, menus, notices and buttons
// look and behave the same everywhere. Information sits in plain Sections with a title; only the big things you tap (menus,
// widgets, main buttons) are raised (neu). Small things are flat. Titles are in Title Case.
import { useContext, useEffect, useRef, useState, useSyncExternalStore, type ReactNode } from 'react'
import { confirmStore } from './confirm'
import { TitleShown } from './titleShown'
import { bubbleStyle, bubbleText } from './theme'
import { formatDay } from './format'
import { cameFrom, normal, rememberParent, usePageTitle } from './nav'

/** Every screen's frame: one width, one gutter, room above the bottom nav. */
export function Page({ children, className = '' }: { children: ReactNode; className?: string }) {
  return <div className={`mx-auto max-w-md px-5 pt-[max(1.25rem,env(safe-area-inset-top))] pb-[calc(2.5rem+env(safe-area-inset-bottom))] ${className}`}>{children}</div>
}

/**
 * The red pill that goes back a level, above a screen's title. When another page sent you here (a task on Home, a
 * link from a different app), it goes back there instead, named for it (DECISIONS.md 381).
 */
export function BackPill(usual: { href: string; label: string }) {
  useEffect(() => rememberParent(usual.href), [usual.href])
  const from = cameFrom()
  const { href, label } = from && normal(from.href) !== normal(usual.href) ? from : usual
  return (
    <a href={href} className="neu-sm mb-3 inline-flex items-center gap-1 rounded-full py-1.5 pr-3.5 pl-2.5 text-xs font-semibold text-danger">
      <svg viewBox="0 0 20 20" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden className="size-3.5">
        <path d="m12 5-5 5 5 5" />
      </svg>
      {label}
    </a>
  )
}

/** Every screen's title. A sub-page gets a back pill above it; `action` sits on the right (a small button or link). */
export function PageHeader({ title, sub, back, action }: { title: ReactNode; sub?: ReactNode; back?: { href: string; label: string }; action?: ReactNode }) {
  usePageTitle(typeof title === 'string' ? title : null)
  return (
    <header>
      {back && <BackPill {...back} />}
      <div className="flex items-center justify-between gap-3">
        <h1 className="min-w-0 truncate text-2xl font-bold tracking-tight">{title}</h1>
        {action}
      </div>
      {sub && <p className="mt-0.5 text-sm text-ink-soft">{sub}</p>}
    </header>
  )
}

/**
 * A small button (DECISIONS.md 198): flat, not raised, so a row of them close together doesn't blur into overlapping
 * shadows. Colored ones (smallBtnOn) get the shared gradient from index.css.
 */
export const smallBtn = 'inline-flex items-center justify-center gap-1 rounded-full bg-ink/[0.07] px-3 py-1.5 text-xs font-semibold transition-colors disabled:opacity-50'
export const smallBtnOn = 'inline-flex items-center justify-center gap-1 rounded-full bg-primary px-3 py-1.5 text-xs font-semibold text-primary-ink transition-colors disabled:opacity-50'

/**
 * Review's cards (DECISIONS.md 214): one padding, one gap between parts (16px), one main button and flat secondary
 * buttons, the same on Review transactions and Review bills.
 */
export const reviewCard = 'animate-rise-in mt-3 rounded-3xl neu p-5'
export const reviewPrimary = 'w-full rounded-2xl bg-primary py-3 text-sm font-semibold text-primary-ink shadow-neu-sm disabled:opacity-40'
export const reviewSecondary = 'rounded-2xl bg-ink/[0.07] py-2.5 text-sm font-semibold text-ink-soft disabled:opacity-50'

/** A gear at the top right of a page that opens its settings (DECISIONS.md 299, 337): Breakdown's, and Home's for the whole app. */
export function GearLink({ href, label }: { href: string; label: string }) {
  return (
    <a href={href} aria-label={label} title={label} className="neu-sm grid size-10 shrink-0 place-items-center rounded-full text-ink-soft">
      <svg viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden className="size-5">
        <path d="M12.22 2h-.44a2 2 0 0 0-2 2v.18a2 2 0 0 1-1 1.73l-.43.25a2 2 0 0 1-2 0l-.15-.08a2 2 0 0 0-2.73.73l-.22.38a2 2 0 0 0 .73 2.73l.15.1a2 2 0 0 1 1 1.72v.51a2 2 0 0 1-1 1.74l-.15.09a2 2 0 0 0-.73 2.73l.22.38a2 2 0 0 0 2.73.73l.15-.08a2 2 0 0 1 2 0l.43.25a2 2 0 0 1 1 1.73V20a2 2 0 0 0 2 2h.44a2 2 0 0 0 2-2v-.18a2 2 0 0 1 1-1.73l.43-.25a2 2 0 0 1 2 0l.15.08a2 2 0 0 0 2.73-.73l.22-.39a2 2 0 0 0-.73-2.73l-.15-.08a2 2 0 0 1-1-1.74v-.5a2 2 0 0 1 1-1.74l.15-.09a2 2 0 0 0 .73-2.73l-.22-.38a2 2 0 0 0-2.73-.73l-.15.08a2 2 0 0 1-2 0l-.43-.25a2 2 0 0 1-1-1.73V4a2 2 0 0 0-2-2z" />
        <circle cx="12" cy="12" r="3" />
      </svg>
    </a>
  )
}

/** A small raised pill button for a header's action ("Add", "Edit"). */
export const headerActionCls = 'neu-sm shrink-0 rounded-full px-3.5 py-1.5 text-xs font-semibold text-accent'

/** The bottom sheet's panel (sheets slide up over a dim backdrop). */
export const sheetCls = 'max-h-[90vh] w-full max-w-md overflow-y-auto rounded-t-3xl bg-surface p-5 pb-[max(1.25rem,env(safe-area-inset-bottom))]'

/** A section's title (DECISIONS.md 444): Title Case, bold, with an optional action on the right. */
export function SectionTitle({ title, action }: { title: ReactNode; action?: ReactNode }) {
  return (
    <div className="sec mb-2 flex items-baseline justify-between gap-3 px-1">
      <h2 className="text-base font-bold">{title}</h2>
      {action}
    </div>
  )
}

/** Information under a title, with no border (DECISIONS.md 444). For a menu or anything you tap, use Card. */
export function Section({ title, action, children, className = '' }: { title?: ReactNode; action?: ReactNode; children: ReactNode; className?: string }) {
  const shown = useContext(TitleShown)
  return (
    <section className={`${shown ? '' : 'mt-8'} ${className}`}>
      {title && !shown && <SectionTitle title={title} action={action} />}
      <div className="px-1">
        <TitleShown.Provider value={false}>{children}</TitleShown.Provider>
      </div>
    </section>
  )
}

/** A raised card, for things you tap: a menu of rows, a widget (DECISIONS.md 444). With a title, it sits above. */
export function Card({ title, action, children, className = '' }: { title?: ReactNode; action?: ReactNode; children: ReactNode; className?: string }) {
  const shown = useContext(TitleShown)
  return (
    <section className={`${shown ? '' : 'mt-8'} ${className}`}>
      {title && !shown && <SectionTitle title={title} action={action} />}
      <div className="neu rounded-3xl">
        <TitleShown.Provider value={false}>{children}</TitleShown.Provider>
      </div>
    </section>
  )
}

/** Rows stacked inside a card, with hairlines between them. */
export function Rows({ children }: { children: ReactNode }) {
  return <ul className="divide-y divide-ink/[0.07]">{children}</ul>
}

/** One row: a label, an optional value, and a chevron when it opens something. */
export function Row({
  label,
  hint,
  value,
  tone,
  icon,
  badge,
  href,
  onClick,
  disabled,
}: {
  label: ReactNode
  /** Not available yet: shown faded and not a link (DECISIONS.md 288). */
  disabled?: boolean
  icon?: ReactNode
  /** A count on the icon's corner, like the tab bar's. */
  badge?: number
  hint?: ReactNode
  value?: ReactNode
  tone?: 'good' | 'danger'
  href?: string
  onClick?: () => void
}) {
  const inner = (
    <>
      {icon && (
        // A longer number stretches the bubble into a pill (DECISIONS.md 210). It starts a little further over the icon so
        // it never reaches the label, which stays lined up with the other rows'.
        <span className={`relative w-7 shrink-0 ${badge ? 'mr-1.5' : ''}`}>
          {icon}
          {!!badge && (
            <span
              className={`absolute -top-1.5 flex ${bubbleText(badge).length > 3 ? 'left-2.5' : bubbleText(badge).length > 2 ? 'left-4' : 'left-5'}`}
              aria-label={`${badge} to do`}
            >
              <CountBubble n={badge} small />
            </span>
          )}
        </span>
      )}
      <span className="min-w-0 flex-1">
        <span className="block">{label}</span>
        {hint && <span className="mt-0.5 block truncate text-xs text-ink-soft">{hint}</span>}
      </span>
      {value !== undefined && (
        <span className={`shrink-0 whitespace-nowrap font-semibold tabular-nums ${tone === 'danger' ? 'text-danger' : tone === 'good' ? 'text-good' : ''}`}>{value}</span>
      )}
      {(href || onClick) && !disabled && <Chevron />}
    </>
  )
  const cls = 'flex w-full items-center gap-3 px-5 py-3.5 text-left text-sm'
  return (
    <li>
      {disabled ? (
        <div className={cls + ' opacity-45'} aria-disabled>
          {inner}
        </div>
      ) : href ? (
        <a href={href} className={cls}>
          {inner}
        </a>
      ) : onClick ? (
        <button type="button" onClick={onClick} className={cls}>
          {inner}
        </button>
      ) : (
        <div className={cls}>{inner}</div>
      )}
    </li>
  )
}

const noticeDot = { danger: 'bg-danger', todo: 'bg-gold', good: 'bg-good' }

/** Something to act on or know about: a colored dot (red problem, gold to do, green good news) and a sentence. */
export function Notice({ tone, href, children }: { tone: keyof typeof noticeDot; href?: string; children: ReactNode }) {
  const inner = (
    <>
      <span aria-hidden className={`mt-1.5 size-2 shrink-0 rounded-full transition-colors duration-300 ${noticeDot[tone]}`} />
      <span className="min-w-0 flex-1">{children}</span>
      {href && <Chevron />}
    </>
  )
  const cls = `${href ? 'neu' : 'neu-sm'} flex items-start gap-3 rounded-2xl px-4 py-3 text-sm`
  // The pressed look comes from the shared button styles (index.css); a status notice that appears slides in there too.
  return href ? (
    <a href={href} className={cls}>
      {inner}
    </a>
  ) : (
    <div role="status" className={cls}>
      {inner}
    </div>
  )
}

/** A small rounded label, e.g. "On track". Flat, like other small things (DECISIONS.md 198, 204): too small for a bevel. */
export function Pill({ tone, children }: { tone?: 'good' | 'danger' | 'todo'; children: ReactNode }) {
  const color = tone === 'good' ? 'text-good' : tone === 'danger' ? 'text-danger' : tone === 'todo' ? 'text-gold-ink' : 'text-ink-soft'
  return <span className={`inline-block rounded-full bg-ink/[0.06] px-3 py-1 text-xs font-semibold transition-colors duration-300 ${color}`}>{children}</span>
}

/** The one main button style (green) and the one secondary style (raised). */
export function Button({
  children,
  onClick,
  kind = 'primary',
  type = 'button',
  disabled,
  className = '',
}: {
  children: ReactNode
  onClick?: () => void
  kind?: 'primary' | 'secondary'
  type?: 'button' | 'submit'
  disabled?: boolean
  className?: string
}) {
  const look = kind === 'primary' ? 'bg-primary shadow-neu-sm text-primary-ink' : 'neu text-ink'
  return (
    <button
      type={type}
      onClick={onClick}
      disabled={disabled}
      className={`${look} w-full rounded-2xl py-3 text-sm font-semibold transition active:neu-inset disabled:opacity-50 ${className}`}
    >
      {children}
    </button>
  )
}

/** The "Are you sure?" sheet that ask() in confirm.ts opens (DECISIONS.md 215). Drawn once, above everything. */
export function ConfirmHost() {
  const req = useSyncExternalStore(confirmStore.subscribe, confirmStore.get)
  useEffect(() => {
    if (!req) return
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && req.answer(false)
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [req])
  if (!req) return null
  return (
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-slate-900/40" onClick={() => req.answer(false)}>
      <div role="alertdialog" aria-modal="true" aria-labelledby="confirm-msg" onClick={(e) => e.stopPropagation()} className={sheetCls}>
        <p id="confirm-msg" className="text-base">
          {req.message}
        </p>
        <div className="mt-5 grid grid-cols-2 gap-3">
          <button type="button" onClick={() => req.answer(false)} className="rounded-2xl neu py-3 text-sm font-semibold">
            Cancel
          </button>
          <button
            type="button"
            autoFocus
            onClick={() => req.answer(true)}
            className={`rounded-2xl py-3 text-sm font-semibold shadow-neu-sm ${req.danger ? 'bg-danger text-primary-ink' : 'bg-primary text-primary-ink'}`}
          >
            {req.yes}
          </button>
        </div>
      </div>
    </div>
  )
}

/** A count in a blue bubble, like the tab bar's: a circle for one digit, a pill for more. Small sits on an icon. Nothing at zero. */
export function CountBubble({ n, small = false }: { n: number; small?: boolean }) {
  if (n <= 0) return null
  return (
    <span
      key={n}
      className={`animate-pop inline-flex items-center justify-center whitespace-nowrap rounded-full font-bold tabular-nums ${small ? 'min-w-4 px-1 text-[10px] leading-4' : 'min-w-5 px-1.5 text-[11px] leading-5'}`}
      style={bubbleStyle}
    >
      {bubbleText(n)}
    </span>
  )
}

export function Chevron() {
  return (
    <svg viewBox="0 0 20 20" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden className="size-4 shrink-0 text-ink-faint">
      <path d="m8 5 5 5-5 5" />
    </svg>
  )
}

/** Three dots that take turns rising: something's on its way (DECISIONS.md 378). Still dots with reduced motion. */
export function Dots({ className = '' }: { className?: string }) {
  return (
    <span aria-hidden className={`dots inline-flex items-center gap-1.5 ${className}`}>
      <span className="size-2 rounded-full bg-ink-faint" />
      <span className="size-2 rounded-full bg-ink-faint" />
      <span className="size-2 rounded-full bg-ink-faint" />
    </span>
  )
}

const RESERVE = 'reserve.'

/** How tall something was the last time it showed on this device, or 0. */
function reserved(id?: string) {
  if (!id) return 0
  try {
    return Math.max(0, Number(localStorage.getItem(RESERVE + id)) || 0)
  } catch {
    return 0
  }
}

/**
 * What shows while something loads (DECISIONS.md 378): a card with three dots, as tall as the thing was the last time it
 * showed here (given an id, see Remember), so nothing above or below it moves when it comes in. With nothing remembered:
 * "cards", a big card (Home, Debt, Savings, Income), or "list", a list's worth (Budget, the history pages, Friends).
 * The dots sit in the middle of the card, whatever its height, and no Easter egg perches on it (it goes when the thing
 * loads; DECISIONS.md 396).
 */
export function Loading({ label = 'Loading', shape = 'cards', id }: { label?: string; shape?: 'cards' | 'list'; id?: string }) {
  const [height] = useState(() => reserved(id))
  return (
    <div role="status" aria-live="polite" data-loading className="flow-root" style={{ height: height || undefined }}>
      <span className="sr-only">{label}…</span>
      <div
        className={`mt-6 flex items-center justify-center rounded-3xl ${height ? '' : shape === 'list' ? 'h-44' : 'h-64'}`}
        style={height ? { height: 'calc(100% - 1.5rem)' } : undefined}
      >
        <Dots />
      </div>
    </div>
  )
}

/**
 * Remembers how tall a thing is on this device (DECISIONS.md 378), so the Loading with the same id keeps its space next
 * time: nothing above or below it moves when it comes in.
 */
export function Remember({ id, children }: { id: string; children: ReactNode }) {
  const ref = useRef<HTMLDivElement>(null)
  useEffect(() => {
    const el = ref.current
    if (!el) return
    const save = () => {
      const h = Math.round(el.getBoundingClientRect().height)
      try {
        if (h > 0) localStorage.setItem(RESERVE + id, String(h))
      } catch {
        // private browsing: nothing is remembered
      }
    }
    const watch = new ResizeObserver(save)
    watch.observe(el)
    return () => watch.disconnect()
  }, [id])
  return (
    <div ref={ref} className="flow-root">
      {children}
    </div>
  )
}

/**
 * A long list in sections (DECISIONS.md 380), each a heading you tap to open or close, with how many it holds. The newest
 * (the first `open`) start open; the rest start closed, so the page stays short.
 */
export function Sections<T>({ sections, open = 1, note, children }: { sections: { key: string; label: string; items: T[] }[]; open?: number; note?: (items: T[]) => string; children: (items: T[]) => ReactNode }) {
  const [shown, setShown] = useState<Record<string, boolean>>({})
  return (
    <>
      {sections.map((g, n) => {
        const isOpen = shown[g.key] ?? n < open
        return (
          <section key={g.key} className="mt-8">
            <button
              type="button"
              onClick={() => setShown((s) => ({ ...s, [g.key]: !isOpen }))}
              aria-expanded={isOpen}
              className="sec mb-2 flex w-full items-center justify-between gap-3 px-1 text-left text-base font-bold"
            >
              <span>{g.label}</span>
              <span className="flex items-center gap-1.5 text-xs font-medium text-ink-soft tabular-nums">
                {note ? note(g.items) : g.items.length}
                <Caret open={isOpen} />
              </span>
            </button>
            {isOpen && children(g.items)}
          </section>
        )
      })}
    </>
  )
}

/** A failed load, said plainly, with a way to try again. */
export function ErrorNotice({ message, onRetry }: { message: string; onRetry?: () => void }) {
  return (
    <div role="alert" className="neu-sm mt-4 rounded-2xl px-4 py-3 text-sm">
      <p className="text-danger">{message}</p>
      {onRetry && (
        <button type="button" onClick={onRetry} className="mt-2 font-semibold text-accent">
          Try Again
        </button>
      )}
    </div>
  )
}

/** A thin bar across the top while the phone has no connection. */
export function OfflineBar() {
  return (
    <div role="status" className="sticky top-0 z-20 bg-ink px-4 py-1.5 pt-[max(0.375rem,env(safe-area-inset-top))] text-center text-xs font-medium text-surface">
      Offline: showing what was saved on this phone.
    </div>
  )
}

/** Across the top in demo mode (DECISIONS.md 213): it's made-up data, and a way out. */
export function DemoBar({ onLeave }: { onLeave: () => void }) {
  return (
    <div role="status" className="sticky top-0 z-20 flex items-center justify-center gap-3 bg-accent px-4 py-1.5 pt-[max(0.375rem,env(safe-area-inset-top))] text-xs font-medium text-white">
      <span>Demo: made-up numbers, just for you</span>
      <button type="button" onClick={onLeave} className="rounded-full bg-white/20 px-2.5 py-0.5 font-semibold">
        Leave demo
      </button>
    </div>
  )
}

/** The caret on a collapsible section: points down when closed, up when open. */
export function Caret({ open }: { open: boolean }) {
  return (
    <svg viewBox="0 0 20 20" fill="none" stroke="currentColor" strokeWidth={2} strokeLinecap="round" strokeLinejoin="round" aria-hidden className={`size-4 shrink-0 transition-transform ${open ? 'rotate-180' : ''}`}>
      <path d="m5 8 5 5 5-5" />
    </svg>
  )
}

/** The button at the bottom of a chart card that opens its own page (DECISIONS.md 237, 240, 241). */
export function CardLink({ href, children }: { href: string; children: ReactNode }) {
  return (
    <a href={href} className="mt-4 flex items-center justify-between rounded-2xl neu-sm px-4 py-2.5 text-sm font-semibold">
      {children}
      <span className="text-ink-soft" aria-hidden>
        ›
      </span>
    </a>
  )
}

/**
 * A date box that looks like one even when empty (DECISIONS.md 235, 261): phones draw an empty date input as blank space, so
 * the box shows the date or "Start date" with a calendar mark, and the real input sits invisibly on top to open the picker.
 */
export function DateField({
  label,
  placeholder,
  value,
  min,
  max,
  onChange,
}: {
  label: string
  placeholder: string
  value: string
  min?: string
  max?: string
  onChange: (v: string) => void
}) {
  return (
    <span className="relative block min-w-0 flex-1">
      <span
        aria-hidden
        className={`flex min-h-11 items-center justify-between gap-2 rounded-xl neu-inset px-3 py-2 text-base ${value ? 'text-ink' : 'text-ink-faint'}`}
      >
        <span className="truncate">{value ? formatDay(value) : placeholder}</span>
        <svg viewBox="0 0 20 20" className="size-4 shrink-0 text-accent" fill="none" stroke="currentColor" strokeWidth="1.6">
          <rect x="3" y="4.5" width="14" height="12" rx="2" />
          <path d="M3 8.5h14M7 3v3M13 3v3" strokeLinecap="round" />
        </svg>
      </span>
      <input
        type="date"
        aria-label={label}
        value={value}
        min={min}
        max={max}
        onChange={(e) => onChange(e.target.value)}
        className="absolute inset-0 h-full w-full cursor-pointer opacity-0"
      />
    </span>
  )
}
