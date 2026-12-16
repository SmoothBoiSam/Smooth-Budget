import type { ReactNode } from 'react'
import type { HomeSummary } from './api'
import { formatCents } from './format'

/**
 * Cards under Budget's Left to Spend card. Anything you can act on (bank sync, a friend's money, this month's income,
 * leftover to send) is in Tasks, behind the button at the top, so only what Tasks doesn't list shows here
 * (DECISIONS.md 283, 294, 337, 424).
 */
export function homeNotices(s: HomeSummary) {
  const notices: { key: string; tone: 'danger' | 'todo' | 'good'; href?: string; text: ReactNode }[] = []
  // Typed amounts and minimums are never cut (DECISIONS.md 347): a plan beyond the month's money says so here instead.
  if (s.overplannedCents > 0)
    notices.push({
      key: 'overplanned',
      tone: 'danger',
      href: '#/budget',
      text: (
        <>
          Planned <b className="tabular-nums">{formatCents(s.overplannedCents)}</b> beyond this month’s money
        </>
      ),
    })
  return notices
}
