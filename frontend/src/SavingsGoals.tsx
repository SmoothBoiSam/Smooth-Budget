import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { savingsApi, type GoalFields, type SavingsGoal, type SavingsSummary } from './api'
import { useResume } from './offline'
import { centsToInput, formatCents, formatMonth, parseDollars } from './format'

/**
 * Savings goals, under the Savings card on Accounts (DECISIONS.md 410): each with progress from its account and a projected
 * date at its account's monthly amount, and adding or editing one.
 */
export function SavingsGoals({ onChanged }: { onChanged?: () => void }) {
  const [s, setS] = useState<SavingsSummary | null>(null)
  const [editing, setEditing] = useState<SavingsGoal | null | undefined>(undefined) // null = adding
  const [notice, setNotice] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)

  const load = useCallback(() => savingsApi.summary().then(setS).catch(() => undefined), [])
  useEffect(() => {
    void load()
  }, [load])
  useResume(load)

  async function act(action: () => Promise<unknown>, message: string) {
    try {
      await action()
      setNotice(message)
      setError(null)
      setEditing(undefined)
      await load()
      onChanged?.()
    } catch (e) {
      setError(e instanceof Error ? e.message : 'Something went wrong.')
    }
  }

  if (!s) return null
  return (
    <section aria-labelledby='goals-h' className='mt-4'>
      <h3 id='goals-h' className='px-1 text-sm font-semibold text-ink-soft'>
        Goals
      </h3>
      {notice && (
        <p role='status' className='mt-2 rounded-2xl neu-inset px-4 py-3 text-sm text-good'>
          {notice}
        </p>
      )}
      {error && (
        <p role='alert' className='mt-2 rounded-2xl neu-inset px-4 py-3 text-sm text-danger'>
          {error}
        </p>
      )}
      <ul className='mt-2 space-y-3'>
        {s.goals.map((g) => (
          <li key={g.id}>
            <GoalCard g={g} onOpen={() => setEditing(g)} />
          </li>
        ))}
      </ul>
      <button type='button' onClick={() => setEditing(null)} className='mt-3 w-full rounded-2xl neu py-3 text-sm font-medium'>
        + Add a goal
      </button>
      {editing !== undefined && (
        <GoalSheet
          goal={editing}
          accounts={s.accounts}
          onClose={() => setEditing(undefined)}
          onSave={(f) => act(() => (editing ? savingsApi.updateGoal(editing.id, f) : savingsApi.addGoal(f)), editing ? 'Saved.' : `Added ${f.name}.`)}
          onRemove={editing && !editing.isStarter ? () => act(() => savingsApi.removeGoal(editing.id), `Removed ${editing.name}.`) : undefined}
        />
      )}
    </section>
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
          </>
        ) : (
          <span className="text-gold-ink">
            No savings planned for it this month, so no date yet
          </span>
        )}
        {g.accountName ? ` · in ${g.accountName}` : ' · tracked by hand'}
      </p>
    </button>
  )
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
  const [err, setErr] = useState<string | null>(null)

  function submit(e: FormEvent) {
    e.preventDefault()
    const t = parseDollars(target)
    const sv = accountId ? null : saved.trim() === '' ? 0 : parseDollars(saved)
    if (!name.trim()) return setErr('Give it a name.')
    if (t === null || t <= 0) return setErr('Enter the target, like 1000.')
    if (!accountId && sv === null) return setErr('Enter what you’ve saved so far in dollars.')
    onSave({ name: name.trim(), targetCents: t, accountId: accountId || null, manualSavedCents: sv })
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
        <p className="mt-4 text-xs text-ink-soft">
          On Auto, its account gets a share of the money your budget leaves over once your cards are paid off: the more a goal still
          needs, the bigger its share.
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
