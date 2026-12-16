import { useState, type FormEvent } from 'react'
import { type GoalFields, type SavingsGoal, type SavingsSummary } from './api'
import { centsToInput, parseDollars } from './format'

const inputCls = 'mt-1 block w-full rounded-xl neu-inset px-3 py-2.5 text-base'

/**
 * A savings goal's form (DECISIONS.md 410, 420): its name, target, and where its progress comes from. It opens from
 * Create New Quest → Savings, and from a Savings Quest's page.
 */
export function GoalSheet({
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
          {goal ? goal.name : 'New Savings Quest'}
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
