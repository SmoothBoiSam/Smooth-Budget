import { useEffect, useState } from 'react'
import { budgetEditApi, type ExtraAccount, type ExtraSettings } from './api'
import { formatCents } from './format'

const formatApr = (bps: number) => `${(bps / 100).toFixed(2).replace(/\.?0+$/, '')}%`

/**
 * Budget settings → Extra money (DECISIONS.md 344, 349): the money your predicted pay leaves over after bills, spending
 * and minimums. Each paycheck sends its share, and what's unspent when a month ends is shared the same way. Shared by Auto
 * (your highest-APR card first, then savings goals by how much each still needs) or by your percentages, which save only
 * when they add up to 100%.
 */
export default function ExtraMoney() {
  const [s, setS] = useState<ExtraSettings | null>(null)
  const [mine, setMine] = useState<Record<string, string> | null>(null) // your percents while editing
  const [busy, setBusy] = useState(false)
  const [status, setStatus] = useState<{ ok: boolean; text: string } | null>(null)

  async function load() {
    const next = await budgetEditApi.extra()
    setS(next)
    setMine(next.auto ? null : start(next))
  }

  useEffect(() => {
    budgetEditApi
      .extra()
      .then((next) => {
        setS(next)
        setMine(next.auto ? null : start(next))
      })
      .catch(() => undefined)
  }, [])

  if (!s || s.accounts.length === 0) return null
  // Accounts with an amount you set get just that; the percentages are the others' (DECISIONS.md 409).
  const sharing = s.accounts.filter((a) => a.setAmountCents == null)

  const value = (id: string) => {
    const n = Number(mine?.[id] ?? '')
    return mine?.[id] !== '' && Number.isInteger(n) && n >= 0 && n <= 100 ? n : null
  }
  const total = mine ? sharing.reduce((t, a) => t + (value(a.id) ?? 0), 0) : 100
  const valid = !!mine && sharing.every((a) => value(a.id) !== null) && total === 100
  const changed = !!mine && (s.auto || sharing.some((a) => value(a.id) !== a.setPercent))

  async function save(auto: boolean) {
    setBusy(true)
    setStatus(null)
    try {
      await budgetEditApi.saveExtra(auto, auto ? null : sharing.map((a) => ({ id: a.id, percent: value(a.id) ?? 0 })).filter((x) => x.percent > 0))
      await load()
      setStatus({ ok: true, text: 'Saved. This month’s budget and your pay tasks follow it now.' })
    } catch (e) {
      setStatus({ ok: false, text: e instanceof Error ? e.message : 'Couldn’t save that.' })
    } finally {
      setBusy(false)
    }
  }

  function pick(auto: boolean) {
    if (auto) {
      if (!s!.auto) void save(true)
      else setMine(null)
    } else if (!mine) setMine(start(s!))
  }

  const seg = (on: boolean) => `flex-1 rounded-xl px-3 py-2 text-sm font-semibold ${on ? 'bg-accent text-accent-ink shadow-neu-sm' : 'neu text-ink-soft'}`
  return (
    <section id="extra" aria-labelledby="extra-h" className="mt-4 rounded-2xl neu px-4 py-3">
      <div className="flex items-baseline justify-between gap-3">
        <h2 id="extra-h" className="text-sm font-medium">
          Extra money
        </h2>
        {/* The running total while you edit (DECISIONS.md 344): Save works only at 100%. */}
        {mine && (
          <span aria-live="polite" className={`text-sm font-semibold tabular-nums ${total === 100 ? 'text-good' : 'text-danger'}`}>
            {total}%
          </span>
        )}
      </div>
      <p className="text-xs text-ink-soft">
        The money your pay leaves over after bills, spending and minimums{s.setAsideCents > 0 && <> ({formatCents(s.setAsideCents)} this month)</>}. Each paycheck
        sends its share, and whatever’s unspent when a month ends is shared the same way.
      </p>

      <div role="radiogroup" aria-label="How extra money is shared" className="mt-3 flex gap-2">
        <button type="button" role="radio" aria-checked={!mine} disabled={busy} onClick={() => pick(true)} className={seg(!mine)}>
          Auto
        </button>
        <button type="button" role="radio" aria-checked={!!mine} disabled={busy} onClick={() => pick(false)} className={seg(!!mine)}>
          My percentages
        </button>
      </div>
      {!mine && <p className="mt-2 text-xs text-ink-soft">Your highest-APR card first. Once your cards are paid off, savings goals, the ones needing the most getting the most.</p>}

      <ul className="mt-2 divide-y divide-ink/[0.07]">
        {s.accounts.map((a) => (
          <li key={a.id} className="flex items-center gap-3 py-2">
            <span className="min-w-0 flex-1">
              <span className="block truncate text-sm font-medium">{a.name}</span>
              <span className="block text-xs text-ink-soft">{describe(a)}</span>
            </span>
            {a.setAmountCents != null ? (
              // Locked: the amount you set on its Debt or Savings page.
              <span className="shrink-0 text-right text-sm font-semibold tabular-nums">
                {formatCents(a.setAmountCents)}
                <span className="block text-[11px] font-normal text-ink-soft">a month, set by you</span>
              </span>
            ) : mine ? (
              <span className="flex w-20 shrink-0 items-center rounded-xl neu-inset px-2 py-1.5">
                <input
                  aria-label={`${a.name}'s percent`}
                  value={mine[a.id] ?? ''}
                  onChange={(e) => setMine({ ...mine, [a.id]: e.target.value.replace(/[^0-9]/g, '').slice(0, 3) })}
                  inputMode="numeric"
                  className="w-full bg-transparent text-right text-base tabular-nums outline-none"
                />
                <span className="pl-0.5 text-sm text-ink-soft">%</span>
              </span>
            ) : (
              <span className="shrink-0 text-sm font-semibold tabular-nums">{a.percent}%</span>
            )}
          </li>
        ))}
      </ul>

      {mine && s.accounts.some((a) => a.paidOff && (value(a.id) ?? 0) > 0) && (
        <p className="mt-1 text-xs text-ink-soft">A paid-off card’s percent is shared by the others until it owes again.</p>
      )}
      {mine && total !== 100 && (
        <p role="alert" className="mt-1 text-xs text-danger">
          These add up to {total}%. Make it 100% to save.
        </p>
      )}
      {s.interestCostCents !== null && s.interestCostCents > 0 && (
        <p className="mt-2 text-xs font-medium text-gold-ink">
          This costs {formatCents(s.interestCostCents)} more in interest than paying the highest rate first.
        </p>
      )}
      {mine && changed && (
        <div className="mt-3 flex gap-3">
          <button type="button" disabled={busy} onClick={() => setMine(s.auto ? null : start(s))} className="flex-1 rounded-2xl neu py-2.5 text-sm font-semibold text-ink-soft">
            Reset
          </button>
          <button
            type="button"
            disabled={!valid || busy}
            onClick={() => void save(false)}
            className="flex-1 rounded-2xl bg-primary py-2.5 text-sm font-semibold text-primary-ink shadow-neu-sm disabled:opacity-50"
          >
            {busy ? 'Saving…' : 'Save'}
          </button>
        </div>
      )}
      {status && (
        <p role="status" className={`mt-2 text-xs ${status.ok ? 'text-good' : 'text-danger'}`}>
          {status.text}
        </p>
      )}
    </section>
  )
}

/**
 * Your percents to start editing from: the ones you set, or Auto's when you haven't, for the accounts sharing the extra
 * money. Scaled to add up to 100% when an account that had a percent now has an amount set instead (DECISIONS.md 409).
 */
function start(s: ExtraSettings): Record<string, string> {
  const sharing = s.accounts.filter((a) => a.setAmountCents == null)
  const any = sharing.some((a) => (a.setPercent ?? 0) > 0)
  const raw = sharing.map((a) => (any ? (a.setPercent ?? 0) : a.percent))
  const sum = raw.reduce((t, n) => t + n, 0)
  const scaled = sum > 0 && sum !== 100 ? raw.map((n) => Math.floor((n * 100) / sum)) : raw
  if (sum > 0 && sum !== 100) {
    const top = scaled.indexOf(Math.max(...scaled))
    scaled[top] += 100 - scaled.reduce((t, n) => t + n, 0)
  }
  return Object.fromEntries(sharing.map((a, i) => [a.id, String(scaled[i])]))
}

function describe(a: ExtraAccount) {
  if (a.paidOff) return 'Paid off'
  const kind = a.kind === 'Card' ? 'Card' : a.kind === 'Loan' ? 'Loan' : 'Savings'
  const apr = a.aprBps !== null && a.kind !== 'Savings' ? ` · ${formatApr(a.aprBps)} APR` : ''
  return `${kind} · ${formatCents(a.balanceCents)}${a.kind === 'Savings' ? ' saved' : ' owed'}${apr}`
}
