import type { PayCheck } from './api'

/** "Fri, Nov 21": how a pay date reads on Plan and in Tasks. */
export const weekday = (iso: string) => {
  const [y, m, d] = iso.split('-').map(Number)
  return new Date(y, m - 1, d).toLocaleDateString('en-US', { weekday: 'short', month: 'short', day: 'numeric' })
}

/** A paid check whose every plan item is done. */
export const finished = (c: PayCheck) => c.isCurrent && !!c.plan && c.plan.items.length > 0 && c.plan.items.every((i) => i.done)

/** "Paid Sat, Dec 5": the check you're on says the day its paycheck landed, early or not (DECISIONS.md 383). */
export const paidTitle = (c: PayCheck) => (c.isCurrent ? `Paid ${weekday(c.landedOn ?? c.payDate)}` : weekday(c.payDate))

/** " · came early: payday is Mon, Dec 7", for a check that landed before its payday; otherwise nothing. */
export const earlyNote = (c: PayCheck) => (c.landedOn && c.landedOn < c.payDate ? ` · came early: payday ${weekday(c.payDate)}` : '')
