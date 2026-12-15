import { useEffect, useState } from 'react'
import { budgetEditApi, debtApi, savingsApi, type ExtraAccount, type ExtraSettings } from './api'
import { centsToInput, formatCents, parseDollars } from './format'
import { Switch } from './NotificationSetting'

const formatApr = (bps: number) => `${(bps / 100).toFixed(2).replace(/\.?0+$/, '')}%`
type Mode = 'amount' | 'percent'

/**
 * Monthly Contributions, at the bottom of Accounts (DECISIONS.md 344, 409, 410): every card, loan and savings account,
 * each on a set amount (a card's or loan's is the extra on top of its minimum) or a percentage of the money your pay leaves
 * over after bills, spending and minimums. Auto picks the percentages (your highest-APR card first, then savings goals by
 * what each still needs); without it, yours have to add up to 100%. One Save sends it all.
 */
export default function MonthlyContributions({ onChanged }: { onChanged?: () => void }) {
  const [s, setS] = useState<ExtraSettings | null>(null)
  const [auto, setAuto] = useState(true)
  const [modes, setModes] = useState<Record<string, Mode>>({})
  const [amounts, setAmounts] = useState<Record<string, string>>({})
  const [pcts, setPcts] = useState<Record<string, string>>({})
  const [busy, setBusy] = useState(false)
  const [status, setStatus] = useState<{ ok: boolean; text: string } | null>(null)

  function show(next: ExtraSettings) {
    setS(next)
    setAuto(next.auto)
    setModes(Object.fromEntries(next.accounts.map((a) => [a.id, a.typedCents === null ? 'percent' : 'amount'])))
    setAmounts(Object.fromEntries(next.accounts.map((a) => [a.id, a.typedCents === null ? '' : centsToInput(a.typedCents)])))
    setPcts(start(next))
  }

  useEffect(() => {
    budgetEditApi
      .extra()
      .then(show)
      .catch(() => undefined)
  }, [])

  if (!s || s.accounts.length === 0) return null

  const sharing = s.accounts.filter((a) => modes[a.id] === 'percent')
  const amountOf = (id: string) => {
    const t = amounts[id]?.trim() ?? ''
    const c = t === '' ? null : parseDollars(t)
    return c !== null && c >= 0 ? c : null
  }
  const pctOf = (id: string) => {
    const t = pcts[id] ?? ''
    const n = Number(t)
    return t !== '' && Number.isInteger(n) && n >= 0 && n <= 100 ? n : null
  }
  const total = sharing.reduce((t, a) => t + (pctOf(a.id) ?? 0), 0)
  const amountsOk = s.accounts.every((a) => modes[a.id] !== 'amount' || amountOf(a.id) !== null)
  const pctsOk = auto || sharing.length === 0 || (sharing.every((a) => pctOf(a.id) !== null) && total === 100)
  const typedNow = (a: ExtraAccount) => (modes[a.id] === 'amount' ? amountOf(a.id) : null)
  const amountChanged = s.accounts.some((a) => typedNow(a) !== a.typedCents || (modes[a.id] === 'amount') !== (a.typedCents !== null))
  const pctChanged = !auto && sharing.some((a) => pctOf(a.id) !== (a.setPercent ?? 0))
  const changed = amountChanged || auto !== s.auto || pctChanged
  // Your own percentages need at least one account on a percentage to add up to 100% (DECISIONS.md 409).
  const noneSharing = !auto && sharing.length === 0
  const valid = amountsOk && pctsOk && !(noneSharing && s.auto)

  async function save() {
    if (!s) return
    setBusy(true)
    setStatus(null)
    try {
      for (const a of s.accounts) {
        const typed = typedNow(a)
        if (typed === a.typedCents) continue
        await (a.kind === 'Savings' ? savingsApi.setAmount(a.id, typed) : debtApi.setAmount(a.id, typed))
      }
      if (auto) {
        if (!s.auto) await budgetEditApi.saveExtra(true, null)
      } else if (sharing.length > 0 && (s.auto || pctChanged || amountChanged)) {
        await budgetEditApi.saveExtra(false, sharing.map((a) => ({ id: a.id, percent: pctOf(a.id) ?? 0 })).filter((x) => x.percent > 0))
      }
      show(await budgetEditApi.extra())
      setStatus({ ok: true, text: 'Saved. This month’s budget and your pay tasks follow it now.' })
      onChanged?.()
    } catch (e) {
      setStatus({ ok: false, text: e instanceof Error ? e.message : 'Couldn’t save that.' })
    } finally {
      setBusy(false)
    }
  }

  function pickMode(a: ExtraAccount, m: Mode) {
    setModes({ ...modes, [a.id]: m })
    if (m === 'amount' && (amounts[a.id] ?? '') === '') setAmounts({ ...amounts, [a.id]: a.typedCents === null ? '' : centsToInput(a.typedCents) })
    if (m === 'percent' && (pcts[a.id] ?? '') === '') setPcts({ ...pcts, [a.id]: '0' })
  }

  const seg = (on: boolean) => `rounded-full px-2.5 py-1 text-[11px] font-semibold ${on ? 'bg-accent text-accent-ink' : 'bg-ink/[0.07] text-ink-soft'}`
  return (
    <section aria-labelledby="contrib-h" className="mt-4 rounded-3xl neu p-5">
      <div className="flex items-center justify-between gap-3">
        <h2 id="contrib-h" className="text-sm font-semibold">
          Monthly Contributions
        </h2>
        {!auto && sharing.length > 0 && (
          <span aria-live="polite" className={`text-sm font-semibold tabular-nums ${total === 100 ? 'text-good' : 'text-danger'}`}>
            {total}%
          </span>
        )}
      </div>

      <div className="mt-3 flex items-center gap-3 rounded-2xl neu-inset px-4 py-3">
        <span className="min-w-0 flex-1">
          <span id="contrib-auto" className="block text-sm font-medium">
            Auto
          </span>
          <span className="block text-xs text-ink-soft">
            {auto ? 'Picks the percentages: your highest-APR card first, then savings goals by what each still needs.' : 'Your own percentages, adding up to 100%.'}
          </span>
        </span>
        <Switch on={auto} disabled={busy} onClick={() => setAuto(!auto)} labelledBy="contrib-auto" />
      </div>

      <ul className="mt-2 divide-y divide-ink/[0.07]">
        {s.accounts.map((a) => {
          const mode = modes[a.id] ?? 'percent'
          return (
            <li key={a.id} className="py-3">
              <div className="flex items-center gap-3">
                <span className="min-w-0 flex-1">
                  <span className="block truncate text-sm font-medium">{a.name}</span>
                  <span className="block text-xs text-ink-soft">{describe(a)}</span>
                </span>
                {mode === 'amount' ? (
                  <span className="flex w-28 shrink-0 items-center rounded-xl neu-inset px-2 py-1.5">
                    <span className="text-sm text-ink-soft">{a.kind === 'Savings' ? '$' : '+$'}</span>
                    <input
                      aria-label={`${a.name}'s amount`}
                      value={amounts[a.id] ?? ''}
                      onChange={(e) => setAmounts({ ...amounts, [a.id]: e.target.value })}
                      inputMode="decimal"
                      placeholder="0"
                      className="w-full bg-transparent text-right text-base tabular-nums outline-none"
                    />
                  </span>
                ) : auto ? (
                  <span className="shrink-0 text-sm font-semibold tabular-nums">{a.typedCents === null ? `${a.percent}%` : 'Auto'}</span>
                ) : (
                  <span className="flex w-20 shrink-0 items-center rounded-xl neu-inset px-2 py-1.5">
                    <input
                      aria-label={`${a.name}'s percent`}
                      value={pcts[a.id] ?? ''}
                      onChange={(e) => setPcts({ ...pcts, [a.id]: e.target.value.replace(/[^0-9]/g, '').slice(0, 3) })}
                      inputMode="numeric"
                      className="w-full bg-transparent text-right text-base tabular-nums outline-none"
                    />
                    <span className="pl-0.5 text-sm text-ink-soft">%</span>
                  </span>
                )}
              </div>
              <div className="mt-2 flex items-center justify-between gap-3">
                <span role="radiogroup" aria-label={`How ${a.name} gets money`} className="flex gap-1.5">
                  <button type="button" role="radio" aria-checked={mode === 'amount'} disabled={busy} onClick={() => pickMode(a, 'amount')} className={seg(mode === 'amount')}>
                    Set Amount
                  </button>
                  <button type="button" role="radio" aria-checked={mode === 'percent'} disabled={busy} onClick={() => pickMode(a, 'percent')} className={seg(mode === 'percent')}>
                    Percentage
                  </button>
                </span>
                <span className="text-right text-[11px] text-ink-soft tabular-nums">
                  {mode === 'amount' && a.kind !== 'Savings' && a.minimumCents > 0
                    ? `over the ${formatCents(a.minimumCents)} ${a.kind === 'Loan' ? 'payment' : 'minimum'}`
                    : a.paidOff && mode === 'percent'
                      ? 'Owes nothing: its share goes to the others'
                      : `${formatCents(a.monthCents)} this month`}
                </span>
              </div>
            </li>
          )
        })}
      </ul>

      {!auto && s.accounts.some((a) => a.paidOff && modes[a.id] === 'percent' && (pctOf(a.id) ?? 0) > 0) && (
        <p className="mt-1 text-xs text-ink-soft">A paid-off card’s percent is shared by the others until it owes again.</p>
      )}
      {!auto && sharing.length > 0 && total !== 100 && (
        <p role="alert" className="mt-1 text-xs text-danger">
          The percentages add up to {total}%. Make it 100% to save.
        </p>
      )}
      {noneSharing && (
        <p className="mt-1 text-xs text-ink-soft">
          Every account has a set amount, so what’s left over is shared by all of them{s.auto ? '. Turn Auto back on, or put one on a percentage.' : '.'}
        </p>
      )}
      {!amountsOk && <p className="mt-1 text-xs text-danger">Type an amount for each account on a set amount.</p>}
      {s.interestCostCents !== null && s.interestCostCents > 0 && (
        <p className="mt-2 text-xs font-medium text-gold-ink">
          This costs {formatCents(s.interestCostCents)} more in interest than paying the highest rate first.
        </p>
      )}
      {changed && (
        <div className="mt-3 flex gap-3">
          <button type="button" disabled={busy} onClick={() => show(s)} className="flex-1 rounded-2xl neu py-2.5 text-sm font-semibold text-ink-soft">
            Reset
          </button>
          <button
            type="button"
            disabled={!valid || busy}
            onClick={() => void save()}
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
 * Your percents to start editing from, for the accounts on a percentage: the ones you set, or Auto's when you haven't.
 * Scaled to add up to 100% when an account that had a percent now has an amount set instead (DECISIONS.md 409).
 */
function start(s: ExtraSettings): Record<string, string> {
  const sharing = s.accounts.filter((a) => a.typedCents === null)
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
