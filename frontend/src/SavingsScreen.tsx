import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { ApiError, savingsApi, type GoalFields, type SavingsGoal, type SavingsSummary } from './api'
import { useResume } from './offline'
import { CardLink, ErrorNotice, Loading, Page, PageHeader } from './ui'
import { BUDGET_BACK } from './nav'
import { AccountsCard } from './Accounts'
import { centsToInput, formatCents, formatMonth, parseDollars } from './format'
import { MonthlyAmount } from './MonthlyAmount'

/**
 * The Savings tab (SPEC 4.5): what you've saved with a chart of it over the last year, each goal with progress from its
 * account's balance and a projected date at its account's monthly amount, and each account's monthly amount: Auto (its
 * goals' pace, once your cards are paid off) or one you type (DECISIONS.md 344).
 */
export default function SavingsScreen({ onSignedOut }: { onSignedOut: () => void }) {
  const [s, setS] = useState<SavingsSummary | null>(null)
  const [editing, setEditing] = useState<SavingsGoal | null | undefined>(undefined) // null = adding
  const [notice, setNotice] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)

  const fail = useCallback(
    (e: unknown) => {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(e instanceof Error ? e.message : 'Something went wrong.')
    },
    [onSignedOut],
  )

  const load = useCallback(async () => {
    try {
      setS(await savingsApi.summary())
      setError(null)
    } catch (e) {
      fail(e)
    }
  }, [fail])

  useEffect(() => {
    void load()
  }, [load])
  useResume(load)

  async function act(action: () => Promise<unknown>, message: string) {
    try {
      await action()
      setNotice(message)
      setEditing(undefined)
      await load()
    } catch (e) {
      fail(e)
    }
  }

  return (
    <Page>
      <PageHeader title="Savings" back={BUDGET_BACK} />
      {notice && (
        <p role="status" className="mt-4 rounded-2xl neu-inset px-4 py-3 text-sm text-good">
          {notice}
        </p>
      )}
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      {!s && !error && <Loading />}

      {s && (
        <>
          <SavedCard s={s} />
          <AccountsCard section="savings" />
          {s.accounts.length > 0 && (
            <section aria-labelledby="monthly-h" className="mt-4 rounded-3xl neu p-5">
              <h2 id="monthly-h" className="text-sm font-semibold">
                Each month
              </h2>
              <p className="mt-0.5 text-xs text-ink-soft">
                Planned this month: <span className="font-semibold text-ink tabular-nums">{formatCents(s.plannedCents)}</span>. Your cards come first, so Auto
                starts saving once they’re paid off. Money left over is shared by{' '}
                <a href="#/budget/plan" className="font-medium text-accent">
                  Extra money ›
                </a>
              </p>
              <ul className="mt-2 divide-y divide-ink/[0.07]">
                {s.accounts.map((a) => {
                  const goals = s.goals.filter((g) => g.accountId === a.id).map((g) => g.name)
                  return (
                    <li key={a.id} className="pt-2.5">
                      <p className="flex items-baseline justify-between gap-3">
                        <span className="truncate text-sm font-medium">
                          {a.name}
                          {a.mask && <span className="text-ink-faint"> ••{a.mask}</span>}
                        </span>
                        <span className="shrink-0 text-sm font-semibold tabular-nums">{formatCents(a.balanceCents)}</span>
                      </p>
                      {goals.length > 0 && <p className="text-xs text-ink-soft">For {goals.join(', ')}</p>}
                      <MonthlyAmount
                        key={String(a.monthlyCents)}
                        name={a.name}
                        typedCents={a.monthlyCents}
                        plannedCents={a.plannedCents}
                        extraCents={a.extraCents}
                        why={a.amountWhy}
                        note={a.amountNote}
                        onSave={async (typed) => {
                          await savingsApi.setAmount(a.id, typed)
                          setNotice(typed === null ? `${a.name} is on Auto.` : `${a.name}: ${formatCents(typed)} each month.`)
                          await load()
                        }}
                      />
                    </li>
                  )
                })}
              </ul>
            </section>
          )}

          <section aria-labelledby="goals-h" className="mt-6">
            <h2 id="goals-h" className="px-1 text-sm font-semibold text-ink-soft">
              Goals
            </h2>
            <ul className="mt-2 space-y-3">
              {s.goals.map((g) => (
                <li key={g.id}>
                  <GoalCard g={g} onOpen={() => setEditing(g)} />
                </li>
              ))}
            </ul>
            <button type="button" onClick={() => setEditing(null)} className="mt-3 w-full rounded-2xl neu py-3 text-sm font-medium">
              + Add a goal
            </button>
          </section>

        </>
      )}

      {editing !== undefined && s && (
        <GoalSheet
          goal={editing}
          accounts={s.accounts}
          onClose={() => setEditing(undefined)}
          onSave={(f) => act(() => (editing ? savingsApi.updateGoal(editing.id, f) : savingsApi.addGoal(f)), editing ? 'Saved.' : `Added ${f.name}.`)}
          onRemove={editing && !editing.isStarter ? () => act(() => savingsApi.removeGoal(editing.id), `Removed ${editing.name}.`) : undefined}
        />
      )}
    </Page>
  )
}

function GoalCard({ g, onOpen }: { g: SavingsGoal; onOpen: () => void }) {
  return (
    <button type="button" onClick={onOpen} className="block w-full rounded-3xl neu p-4 text-left">
      <div className="flex items-baseline justify-between gap-3">
        <span className="truncate font-semibold">{g.name}</span>
        <span className="shrink-0 text-sm tabular-nums">
          <span className="font-semibold">{formatCents(g.savedCents)}</span> <span className="text-ink-soft">of {formatCents(g.targetCents)}</span>
        </span>
      </div>
      <div className="mt-2 h-2 overflow-hidden rounded-full neu-inset" aria-hidden>
        <div className={`h-full rounded-full ${g.reached ? 'bg-good' : 'bg-gold'}`} style={{ width: `${g.percent}%` }} />
      </div>
      <p className="mt-1.5 text-xs text-ink-soft">
        {g.reached ? (
          <span className="font-medium text-good">Reached</span>
        ) : g.projectedDate ? (
          <>
            On track for <span className="font-medium text-ink-soft">{formatMonth(g.projectedDate)}</span> at {formatCents(g.monthlyCents)} a month
            {g.monthlySource === 'pace' ? ' (your pace lately)' : ''}
            {g.targetDate && g.projectedDate > g.targetDate && <span className="font-medium text-gold-ink"> · wanted by {formatMonth(g.targetDate)}</span>}
          </>
        ) : (
          <span className="text-gold-ink">
            No savings planned for it this month, so no date yet{g.targetDate ? ` · wanted by ${formatMonth(g.targetDate)}` : ''}
          </span>
        )}
        {g.accountName ? ` · in ${g.accountName}` : ' · tracked by hand'}
      </p>
    </button>
  )
}

/**
 * Saved (DECISIONS.md 241): the total in savings now, a chart of it at the end of each month over the last year (one line,
 * the title names it; hover or touch for a month), and a button to every savings transaction, like the Debt tab's cards.
 */
function SavedCard({ s }: { s: SavingsSummary }) {
  const points = s.history
  const chart = points.length > 1 && points.some((p) => p.balanceCents !== 0)
  return (
    <section aria-labelledby="saved-h" className="mt-4 rounded-3xl neu p-5">
      <h2 id="saved-h" className="text-sm font-semibold">
        Saved
      </h2>
      <p className="text-4xl font-bold tabular-nums tracking-tight">{formatCents(s.totalSavedCents)}</p>
      {s.accounts.length === 0 && <p className="mt-2 text-xs text-ink-soft">No savings account yet. Add it in More → Bank connections, or import its CSV.</p>}
      {chart && <SavingsChart points={points} />}
      <CardLink href="#/transactions?type=savings&back=savings">Savings transactions</CardLink>
    </section>
  )
}

/** Total in savings at the end of each month. */
function SavingsChart({ points }: { points: { date: string; balanceCents: number }[] }) {
  const [hover, setHover] = useState<number | null>(null)
  const W = 340
  const H = 140
  const pad = { l: 44, r: 8, t: 10, b: 22 }
  const values = points.map((p) => Math.max(0, p.balanceCents))
  const top = niceCeil(Math.max(...values, 1))
  const x = (i: number) => pad.l + (i / (points.length - 1)) * (W - pad.l - pad.r)
  const y = (c: number) => pad.t + (1 - c / top) * (H - pad.t - pad.b)
  const line = values.map((v, i) => `${i === 0 ? 'M' : 'L'}${x(i).toFixed(1)},${y(v).toFixed(1)}`).join('')
  const area = `${line}L${x(points.length - 1).toFixed(1)},${y(0)}L${x(0)},${y(0)}Z`
  const h = hover === null ? null : points[hover]

  function onMove(e: React.PointerEvent<SVGSVGElement>) {
    const box = e.currentTarget.getBoundingClientRect()
    const px = ((e.clientX - box.left) / box.width) * W
    const i = Math.round(((px - pad.l) / (W - pad.l - pad.r)) * (points.length - 1))
    setHover(Math.max(0, Math.min(points.length - 1, i)))
  }

  return (
    <figure className="mt-3">
      <figcaption className="flex items-baseline justify-between gap-3 text-xs text-ink-soft">
        <span>The last year</span>
        <span className="tabular-nums" aria-live="polite">
          {h ? `${formatMonth(h.date)}: ${formatCents(Math.max(0, h.balanceCents))}` : ''}
        </span>
      </figcaption>
      <svg
        viewBox={`0 0 ${W} ${H}`}
        className="mt-2 w-full touch-none select-none"
        role="img"
        aria-label={`Savings went from ${formatCents(values[0])} to ${formatCents(values[values.length - 1])} over the last year.`}
        onPointerMove={onMove}
        onPointerDown={onMove}
        onPointerLeave={() => setHover(null)}
      >
        {[0, 0.5, 1].map((f) => (
          <g key={f}>
            <line x1={pad.l} x2={W - pad.r} y1={y(top * f)} y2={y(top * f)} className="stroke-slate-200" strokeWidth={1} />
            <text x={pad.l - 6} y={y(top * f) + 3} textAnchor="end" className="fill-slate-500 text-[10px] tabular-nums">
              {shortMoney(top * f)}
            </text>
          </g>
        ))}
        <path d={area} className="fill-emerald-600" fillOpacity={0.12} />
        <path d={line} className="stroke-emerald-600" strokeWidth={2} fill="none" strokeLinejoin="round" strokeLinecap="round" />
        {[0, points.length - 1].map((i) => (
          <text key={i} x={x(i)} y={H - 6} textAnchor={i === 0 ? 'start' : 'end'} className="fill-slate-500 text-[10px]">
            {formatMonth(points[i].date)}
          </text>
        ))}
        {h && hover !== null && (
          <g>
            <line x1={x(hover)} x2={x(hover)} y1={pad.t} y2={y(0)} className="stroke-slate-400" strokeWidth={1} strokeDasharray="3 3" />
            <circle cx={x(hover)} cy={y(Math.max(0, h.balanceCents))} r={4} className="fill-emerald-600 stroke-white" strokeWidth={2} />
          </g>
        )}
      </svg>
    </figure>
  )
}

function niceCeil(cents: number) {
  const dollars = cents / 100
  const pow = 10 ** Math.floor(Math.log10(dollars))
  const step = [1, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10].map((m) => m * pow).find((v) => v >= dollars) ?? 10 * pow
  return step * 100
}

function shortMoney(cents: number) {
  const d = cents / 100
  return d >= 1000 ? `$${(d / 1000).toFixed(d % 1000 === 0 ? 0 : 1)}k` : `$${Math.round(d)}`
}

const inputCls = 'mt-1 block w-full rounded-xl neu-inset px-3 py-2.5 text-base'

function GoalSheet({
  goal,
  accounts,
  onClose,
  onSave,
  onRemove,
}: {
  goal: SavingsGoal | null
  accounts: SavingsSummary['accounts']
  onClose: () => void
  onSave: (f: GoalFields) => void
  onRemove?: () => void
}) {
  const [name, setName] = useState(goal?.name ?? '')
  const [target, setTarget] = useState(goal ? centsToInput(goal.targetCents) : '')
  const [accountId, setAccountId] = useState<string>(goal ? (goal.accountId ?? '') : (accounts[0]?.id ?? ''))
  const [saved, setSaved] = useState(goal?.manualSavedCents != null ? centsToInput(goal.manualSavedCents) : '')
  const [by, setBy] = useState(goal?.targetDate ? goal.targetDate.slice(0, 7) : '')
  const [err, setErr] = useState<string | null>(null)

  function submit(e: FormEvent) {
    e.preventDefault()
    const t = parseDollars(target)
    const sv = accountId ? null : saved.trim() === '' ? 0 : parseDollars(saved)
    if (!name.trim()) return setErr('Give it a name.')
    if (t === null || t <= 0) return setErr('Enter the target, like 1000.')
    if (!accountId && sv === null) return setErr('Enter what you’ve saved so far in dollars.')
    onSave({ name: name.trim(), targetCents: t, accountId: accountId || null, manualSavedCents: sv, targetDate: by ? `${by}-01` : null })
  }

  return (
    <div className="fixed inset-0 z-20 flex items-end justify-center bg-slate-900/40" onClick={onClose}>
      <form
        role="dialog"
        aria-modal="true"
        aria-labelledby="goal-h"
        onSubmit={submit}
        onClick={(e) => e.stopPropagation()}
        className="max-h-[90vh] w-full max-w-md overflow-y-auto rounded-t-3xl bg-surface p-5 pb-[max(1.25rem,env(safe-area-inset-bottom))]"
      >
        <h2 id="goal-h" className="text-lg font-semibold">
          {goal ? goal.name : 'Add a goal'}
        </h2>
        {goal?.isStarter && <p className="text-xs text-ink-soft">Your starter emergency fund.</p>}
        <label className="mt-4 block">
          <span className="text-sm font-medium text-ink-soft">Name</span>
          <input value={name} onChange={(e) => setName(e.target.value)} placeholder="e.g. Trip" className={inputCls} />
        </label>
        <label className="mt-4 block">
          <span className="text-sm font-medium text-ink-soft">Target</span>
          <Money value={target} onChange={setTarget} label="Target" />
        </label>
        <label className="mt-4 block">
          <span className="text-sm font-medium text-ink-soft">Progress comes from</span>
          <select value={accountId} onChange={(e) => setAccountId(e.target.value)} className={inputCls}>
            {accounts.map((a) => (
              <option key={a.id} value={a.id}>
                {a.name} balance
              </option>
            ))}
            <option value="">I’ll track it by hand</option>
          </select>
        </label>
        {!accountId && (
          <label className="mt-4 block">
            <span className="text-sm font-medium text-ink-soft">Saved so far</span>
            <Money value={saved} onChange={setSaved} label="Saved so far" />
          </label>
        )}
        <label className="mt-4 block">
          <span className="text-sm font-medium text-ink-soft">Reach it by (optional)</span>
          <input type="month" value={by} onChange={(e) => setBy(e.target.value)} className={inputCls} />
        </label>
        <p className="mt-4 text-xs text-ink-soft">
          {goal?.isStarter
            ? 'On Auto, its account builds this over 6 months, or by the date you pick, once your cards are paid off.'
            : 'On Auto, its account saves what’s left over the months to this date, once your cards are paid off. No date: Auto plans nothing for it, but money left over can still go there.'}
        </p>
        {err && (
          <p role="alert" className="mt-4 rounded-2xl neu-inset px-4 py-3 text-sm text-danger">
            {err}
          </p>
        )}
        {onRemove && (
          <button type="button" onClick={onRemove} className="mt-3 w-full py-2 text-sm font-medium text-danger">
            Remove this goal
          </button>
        )}
        <div className="mt-5 flex gap-3">
          <button type="button" onClick={onClose} className="flex-1 rounded-2xl neu py-3 font-semibold text-danger text-sm">
            Cancel
          </button>
          <button type="submit" className="flex-1 rounded-2xl bg-primary shadow-neu-sm py-3 font-semibold text-primary-ink text-sm">
            Save
          </button>
        </div>
      </form>
    </div>
  )
}

function Money({ value, onChange, label }: { value: string; onChange: (v: string) => void; label: string }) {
  return (
    <div className={`${inputCls} flex items-center`}>
      <span className="text-sm text-ink-soft">$</span>
      <input aria-label={label} value={value} onChange={(e) => onChange(e.target.value)} inputMode="decimal" className="w-full bg-transparent px-1 text-right tabular-nums outline-none" />
    </div>
  )
}
