import type { TripStep } from './api'

// A trip step's icon (DECISIONS.md 465, 466): a train for a commute, a plane for flights, a bed for an overnight. The trip
// card's progress line and the trip page's use the same ones.

export function StepIcon({ kind, size }: { kind: TripStep['kind']; size: number }) {
  if (kind === 'flight')
    return (
      <svg viewBox="0 0 24 24" width={size} height={size} aria-hidden>
        <path
          transform="rotate(90 12 12)"
          d="M12 2c.8 0 1.4.7 1.4 1.6v5.3l7.6 4.6v2l-7.6-2.4v4.6l2.2 1.7v1.6L12 20l-3.6 1v-1.6l2.2-1.7v-4.6L3 15.5v-2l7.6-4.6V3.6C10.6 2.7 11.2 2 12 2z"
          fill="currentColor"
        />
      </svg>
    )
  if (kind === 'overnight')
    return (
      <svg viewBox="0 0 24 24" width={size} height={size} aria-hidden fill="none" stroke="currentColor" strokeWidth={2.2} strokeLinecap="round" strokeLinejoin="round">
        <path d="M3 6v13M3 15h18v4M21 15v-3a3 3 0 0 0-3-3h-7v6" />
        <circle cx="7" cy="11.5" r="1.8" fill="currentColor" stroke="none" />
      </svg>
    )
  return (
    <svg viewBox="0 0 24 24" width={size} height={size} aria-hidden fill="none" stroke="currentColor" strokeWidth={2.2} strokeLinecap="round" strokeLinejoin="round">
      <rect x="5" y="3" width="14" height="14" rx="3" />
      <path d="M5 11h14M9 21l1.5-4M15 21l-1.5-4" />
      <circle cx="9" cy="14" r="0.6" fill="currentColor" />
      <circle cx="15" cy="14" r="0.6" fill="currentColor" />
    </svg>
  )
}

/**
 * One stop on a progress line: the step you're on is a green disc with a white icon, larger; a done one a green icon; one
 * still to come a faint one. Each sits on the page's color so the line passes behind it.
 */
export function StepStop({ kind, now, done }: { kind: TripStep['kind']; now: boolean; done: boolean }) {
  return (
    <span className={`relative flex items-center justify-center rounded-full ${now ? 'size-8 bg-good text-white' : done ? 'size-5 bg-surface text-good' : 'size-5 bg-surface text-ink-faint'}`}>
      <StepIcon kind={kind} size={now ? 18 : 14} />
    </span>
  )
}
