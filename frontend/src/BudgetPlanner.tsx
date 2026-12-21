import { useEffect, useState, type ReactNode } from 'react'
import { budgetEditApi, type Category, type GeneratorProposal, listedType } from './api'
import CategorySetup from './CategorySetup'
import { centsToInput, formatCents, parseDollars } from './format'
import { Section, smallBtn, smallBtnOn } from './ui'

const groups: { type: Category['type']; label: string }[] = [
  { type: 'Variable', label: 'Spending Categories' },
  { type: 'FixedBill', label: 'Bills' },
  { type: 'DebtPayment', label: 'Debt Payments' },
  { type: 'SavingsTransfer', label: 'Savings' },
]

/**
 * The budget generator (SPEC 6.1): proposes every limit from recent history with its reason, shows income
 * vs planned with an explicit remainder, lets the user edit everything, then applies it.
 * The proposal comes from the server; totals here just add up the numbers on screen.
 */
export default function BudgetPlanner({ onApplied, top }: { onApplied: (message: string) => void; top?: (p: GeneratorProposal) => ReactNode }) {
  const [p, setP] = useState<GeneratorProposal | null>(null)
  const [income, setIncome] = useState('')
  const [partner, setPartner] = useState('')
  const [limits, setLimits] = useState<Record<string, string>>({})
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [setup, setSetup] = useState(false)
  const [reload, setReload] = useState(0)

  useEffect(() => {
    budgetEditApi
      .generator()
      .then((r) => {
        setP(r)
        setSetup(r.needsCategorySetup)
        setIncome(centsToInput(r.incomeCents))
        setPartner(centsToInput(r.partnerCents))
        setLimits(Object.fromEntries(r.categories.map((c) => [c.categoryId, centsToInput(c.proposedCents)])))
      })
      .catch((e) => setError(e instanceof Error ? e.message : 'Could not build a proposal.'))
  }, [reload])

  if (error && !p) return <p role="alert" className="mt-4 rounded-2xl neu-inset px-4 py-3 text-sm text-danger">{error}</p>
  if (!p) return <p className="mt-10 text-center text-ink-faint">Looking at your history…</p>

  if (setup)
    return (
      <CategorySetup
        firstTime={p.needsCategorySetup}
        onCancel={p.needsCategorySetup ? undefined : () => setSetup(false)}
        onDone={() => {
          setP(null)
          setSetup(false)
          setReload((n) => n + 1)
        }}
      />
    )

  async function setAutomatic(on: boolean) {
    setBusy(true)
    setError(null)
    try {
      await budgetEditApi.saveSettings(on)
      setP(null)
      setReload((n) => n + 1)
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Could not save.')
    } finally {
      setBusy(false)
    }
  }

  if (p.automatic) return <AutomaticView p={p} top={top?.(p)} busy={busy} error={error} onTurnOff={() => void setAutomatic(false)} />

  const incomeCents = parseDollars(income)
  const partnerCents = parseDollars(partner)
  const parsed = p.categories.map((c) => ({ c, cents: parseDollars(limits[c.categoryId] ?? '') }))
  const invalid = incomeCents === null || partnerCents === null || parsed.some((x) => x.cents === null)
  const planned = parsed.reduce((sum, x) => sum + (x.cents ?? 0), 0)
  const remainder = (incomeCents ?? 0) + (partnerCents ?? 0) - planned
  const waiting = p.categorization.filed + p.categorization.guesses

  async function apply() {
    if (invalid) return
    setBusy(true)
    setError(null)
    try {
      await budgetEditApi.applyGenerator(incomeCents!, partnerCents!, parsed.map((x) => ({ categoryId: x.c.categoryId, limitCents: x.cents! })))
      onApplied('Your budget is set. Limits apply from this month on.')
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Could not save.')
      setBusy(false)
    }
  }

  return (
    <div className="pb-6">
      <p className="mt-2 px-1 text-sm text-ink-soft">
        {p.monthsUsed === 0 ? 'Not enough history yet.' : `From your last ${p.monthsUsed} complete ${p.monthsUsed === 1 ? 'month' : 'months'}.`}
      </p>
      {waiting > 0 && (
        <a href="#/tasks/transactions" className="mt-3 block rounded-2xl neu-sm px-4 py-3 text-sm">
          {waiting} {waiting === 1 ? 'purchase' : 'purchases'} to review ›
        </a>
      )}
      <Section title="Automatic Budget">
        <button type="button" disabled={busy} onClick={() => void setAutomatic(true)} className={smallBtnOn}>
          Turn On
        </button>
      </Section>
      <button type="button" onClick={() => setSetup(true)} className={`${smallBtn} mt-3 text-ink`}>
        Find Categories From History
      </button>
      {p.uncategorizedCount > 0 && (
        <a href="#/tasks/transactions" className="mt-3 block rounded-2xl neu-inset px-4 py-3 text-sm text-gold-ink">
          {p.uncategorizedCount} {p.uncategorizedCount === 1 ? 'purchase has' : 'purchases have'} no category ›
        </a>
      )}

      <section className="mt-4 rounded-3xl neu p-4">
        <label className="block">
          <span className="text-sm font-medium">Your expected income this month</span>
          <MoneyInput value={income} onChange={setIncome} label="Your expected income" />
        </label>
        <label className="mt-3 block">
          <span className="text-sm font-medium">{p.partnerName ? `From ${p.partnerName}` : 'From friends'}, expected</span>
          <MoneyInput value={partner} onChange={setPartner} label="Contributions from friends expected" />
        </label>
        <dl className="mt-4 grid grid-cols-3 gap-2 text-center">
          <div className="rounded-xl neu-inset p-2">
            <dt className="text-xs text-ink-soft">Money In</dt>
            <dd className="text-sm font-semibold tabular-nums">{formatCents((incomeCents ?? 0) + (partnerCents ?? 0))}</dd>
          </div>
          <div className="rounded-xl neu-inset p-2">
            <dt className="text-xs text-ink-soft">Planned</dt>
            <dd className="text-sm font-semibold tabular-nums">{formatCents(planned)}</dd>
          </div>
          <div className={`rounded-xl p-2 ${remainder < 0 ? 'neu-inset' : 'neu-inset'}`}>
            <dt className="text-xs text-ink-soft">{remainder < 0 ? 'Over Income' : 'Unallocated'}</dt>
            <dd className={`text-sm font-semibold tabular-nums ${remainder < 0 ? 'text-danger' : ''}`}>{formatCents(Math.abs(remainder))}</dd>
          </div>
        </dl>
        {remainder < 0 && (
          <p role="alert" className="mt-3 rounded-2xl neu-inset px-4 py-3 text-sm text-danger">
            This spends more than you expect to earn.
          </p>
        )}
      </section>

      {groups.map((g) => {
        const rows = parsed.filter((x) => listedType(x.c) === g.type)
        if (rows.length === 0) return null
        return (
          <section key={g.type} className="mt-8" aria-labelledby={`plan-${g.type}`}>
            <h2 id={`plan-${g.type}`} className="sec px-1 text-base font-bold">
              {g.label}
            </h2>
            <ul className="mt-2 divide-y divide-ink/[0.07] overflow-hidden rounded-2xl neu">
              {rows.map(({ c, cents }) => (
                <li key={c.categoryId} className="px-4 py-3">
                  <div className="flex items-center justify-between gap-3">
                    <span className="min-w-0 flex-1 truncate text-sm font-medium">{c.name}</span>
                    <div className="w-32 shrink-0">
                      <MoneyInput
                        value={limits[c.categoryId] ?? ''}
                        onChange={(v) => setLimits({ ...limits, [c.categoryId]: v })}
                        label={`${c.name} limit`}
                        invalid={cents === null}
                        compact
                      />
                    </div>
                  </div>
                  {c.currentLimitCents !== c.proposedCents && <p className="mt-1 text-xs text-ink-soft">Now {formatCents(c.currentLimitCents)}</p>}
                </li>
              ))}
            </ul>
          </section>
        )
      })}

      {error && (
        <p role="alert" className="mt-4 rounded-2xl neu-inset px-4 py-3 text-sm text-danger">
          {error}
        </p>
      )}
      <button
        type="button"
        onClick={apply}
        disabled={busy || invalid}
        className="mt-6 w-full rounded-2xl bg-primary shadow-neu-sm py-3 font-semibold text-primary-ink disabled:opacity-50 text-sm"
      >
        {busy ? 'Saving…' : remainder < 0 ? 'Use This Budget Anyway' : 'Use This Budget'}
      </button>
    </div>
  )
}

/**
 * With the automatic budget on: what's above it (<paramref name="top"/>: adding a spending category, DECISIONS.md 408) and
 * the switch to turn it off. There's nothing to confirm.
 */
function AutomaticView({ top, busy, error, onTurnOff }: { p: GeneratorProposal; top: ReactNode; busy: boolean; error: string | null; onTurnOff: () => void }) {
  // The off switch has extra room above it, apart from the budget, and the usual gap below (DECISIONS.md 299).
  return (
    <div>
      {/* Each line's amount and why are on Breakdown and the line's own page now (DECISIONS.md 408), not listed again here. */}
      {top}
      {error && (
        <p role="alert" className="mt-4 rounded-2xl neu-inset px-4 py-3 text-sm text-danger">
          {error}
        </p>
      )}
      <Section title="Automatic Budget">
        <button type="button" disabled={busy} onClick={onTurnOff} className="w-full rounded-2xl neu py-3 text-sm font-semibold text-ink-soft disabled:opacity-50">
          Turn Off
        </button>
      </Section>
    </div>
  )
}

function MoneyInput({ value, onChange, label, invalid, compact }: { value: string; onChange: (v: string) => void; label: string; invalid?: boolean; compact?: boolean }) {
  return (
    <div className={`flex items-center rounded-xl neu-inset px-3 ${invalid ? 'ring-2 ring-danger' : ''} ${compact ? '' : 'mt-1'}`}>
      <span className="text-sm text-ink-soft">$</span>
      <input
        aria-label={label}
        aria-invalid={invalid}
        value={value}
        onChange={(e) => onChange(e.target.value)}
        inputMode="decimal"
        className={`block w-full bg-transparent px-1 text-right tabular-nums outline-none ${compact ? 'py-1.5 text-sm' : 'py-2.5 text-base'}`}
      />
    </div>
  )
}
