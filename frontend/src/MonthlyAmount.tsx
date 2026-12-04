import { useState, type FormEvent } from 'react'
import { centsToInput, formatCents, parseDollars } from './format'

/**
 * A card's, loan's or savings account's monthly amount (DECISIONS.md 344): Auto (the default) or an amount you type, which
 * the budget always plans. Under it, this month's amount, its share of the money set aside, and why. A card on Auto can have
 * a payoff date: Auto then plans enough to pay it off by then, counting its APR.
 */
export function MonthlyAmount({
  name,
  typedCents,
  plannedCents,
  extraCents,
  why,
  note,
  payoffBy,
  onSave,
}: {
  name: string
  typedCents: number | null
  /** This month's amount, its share of the money set aside included. */
  plannedCents: number
  /** Its share of the money set aside. */
  extraCents: number
  why: string | null
  note: string | null
  /** A card's payoff date ("2027-08-01"), or null; undefined for a loan or savings account, which have none. */
  payoffBy?: string | null
  onSave: (typedCents: number | null, payoffBy: string | null) => Promise<void>
}) {
  const [mode, setMode] = useState<'auto' | 'set'>(typedCents === null ? 'auto' : 'set')
  const [dollars, setDollars] = useState(typedCents !== null ? centsToInput(typedCents) : '')
  const [busy, setBusy] = useState(false)
  const [err, setErr] = useState<string | null>(null)
  const card = payoffBy !== undefined
  const own = plannedCents - extraCents

  async function save(typed: number | null, by: string | null) {
    setBusy(true)
    setErr(null)
    try {
      await onSave(typed, by)
    } catch (e) {
      setErr(e instanceof Error ? e.message : 'Couldn’t save that.')
    } finally {
      setBusy(false)
    }
  }

  function pick(next: 'auto' | 'set') {
    if (next === mode) return
    setMode(next)
    if (next === 'auto') void save(null, payoffBy ?? null)
    else if (!dollars) setDollars(centsToInput(own))
  }

  function submit(e: FormEvent) {
    e.preventDefault()
    const c = parseDollars(dollars)
    if (c === null || c < 0) return setErr('Enter an amount in dollars, like 150.')
    void save(c, null)
  }

  const seg = (on: boolean) => `rounded-full px-3 py-1 text-xs font-semibold ${on ? 'bg-accent text-accent-ink shadow-neu-sm' : 'text-ink-soft'}`
  return (
    <div className="mt-1 mb-2.5 rounded-2xl neu-inset px-3 py-2.5">
      <div className="flex items-center justify-between gap-3">
        <span className="text-xs font-medium">Each month</span>
        <span role="radiogroup" aria-label={`${name}'s monthly amount`} className="flex gap-1">
          <button type="button" role="radio" aria-checked={mode === 'auto'} disabled={busy} onClick={() => pick('auto')} className={seg(mode === 'auto')}>
            Auto
          </button>
          <button type="button" role="radio" aria-checked={mode === 'set'} disabled={busy} onClick={() => pick('set')} className={seg(mode === 'set')}>
            Set amount
          </button>
        </span>
      </div>

      {mode === 'set' && (
        <form onSubmit={submit} className="mt-2 flex items-center gap-2">
          <span className="flex min-w-0 flex-1 items-center rounded-xl neu px-3 py-1.5">
            <span className="text-sm text-ink-soft">$</span>
            <input
              aria-label={`${name}'s amount each month`}
              value={dollars}
              onChange={(e) => setDollars(e.target.value)}
              inputMode="decimal"
              className="w-full bg-transparent px-1 text-right text-base tabular-nums outline-none"
            />
          </span>
          <button type="submit" disabled={busy} className="shrink-0 rounded-full bg-primary px-4 py-2 text-xs font-semibold text-primary-ink shadow-neu-sm disabled:opacity-50">
            {busy ? 'Saving…' : 'Save'}
          </button>
        </form>
      )}

      {mode === 'auto' && card && (
        <label className="mt-2 flex items-center justify-between gap-3 text-xs">
          <span className="text-ink-soft">Pay off by</span>
          <span className="flex items-center gap-2">
            <input
              type="month"
              aria-label={`Pay ${name} off by`}
              value={payoffBy ? payoffBy.slice(0, 7) : ''}
              disabled={busy}
              onChange={(e) => void save(null, e.target.value ? `${e.target.value}-01` : null)}
              className="rounded-xl neu px-2 py-1 text-sm tabular-nums"
            />
          </span>
        </label>
      )}

      <p className="mt-2 text-xs text-ink-soft">
        This month <span className="font-semibold text-ink tabular-nums">{formatCents(plannedCents)}</span>
        {extraCents > 0 && (
          <span className="tabular-nums">
            {' '}
            ({formatCents(own)} planned + {formatCents(extraCents)} set aside)
          </span>
        )}
        {why && <span className="block">{why}</span>}
        {mode === 'auto' && card && !payoffBy && <span className="block">Pick a date and Auto plans enough to pay it off by then.</span>}
      </p>
      {note && <p className="mt-1 text-xs font-medium text-gold-ink">{note}</p>}
      {err && (
        <p role="alert" className="mt-1 text-xs text-danger">
          {err}
        </p>
      )}
    </div>
  )
}
