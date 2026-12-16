import { useCallback, useEffect, useState, type FormEvent, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { ApiError, questsApi, savingsApi, type MilestoneInfo, type QuestInfo, type QuestInput, type QuestsOverview, type SavingsSummary, type Todo } from './api'
import { ask } from './confirm'
import { addDays, isoDay } from './days'
import { icons } from './icons'
import { QUESTS_BACK, redirect } from './nav'

/** Once a quest is started, the steps to it are done: its back button goes up to Quests. */
const started = (id: string) => redirect(`#/quests/quest/${id}`, (h) => h.startsWith('#/quests/new') || h === '#/quests/quest/new')
import { useResume } from './offline'
import { PayCheckTasks } from './PayTasksScreen'
import { fieldCls, labelCls } from './pets'
import { Field } from './PetsParts'
import { GoalSheet } from './SavingsGoals'
import { Button, Card, DateField, ErrorNotice, Loading, Page, PageHeader, sheetCls, smallBtn, smallBtnOn } from './ui'

// Smooth Quests' quests (plan 5.3, DECISIONS.md 387–389, 420): quests you make, with milestones and tasks, and quests
// that track themselves: a savings goal, paying off a card or loan, and each paycheck's steps.

const message = (e: unknown) => (e instanceof Error ? e.message : 'Something went wrong.')

const kindText: Record<QuestInfo['kind'], string> = { manual: 'Quest', savings: 'Savings Quest', debt: 'Debt Payoff Quest', payperiod: 'Pay Period' }

/** A quest's icon by its kind: mountains for one you made, the piggy bank, the card, the pay checklist. */
const questIcon = (q: Pick<QuestInfo, 'kind'>) =>
  q.kind === 'savings' ? icons.savings : q.kind === 'debt' ? icons.debt : q.kind === 'payperiod' ? icons.payTasks : icons.quests

/** "Dec 5" (with the year when it isn't this one). */
function dateText(iso: string) {
  const [y, m, d] = iso.split('-').map(Number)
  const opts: Intl.DateTimeFormatOptions = { month: 'short', day: 'numeric' }
  if (y !== new Date().getFullYear()) opts.year = 'numeric'
  return new Date(y, m - 1, d).toLocaleDateString('en-US', opts)
}

/** On track (green) or behind (gold): never red, there are no penalties here. */
export function PacePill({ q }: { q: QuestInfo }) {
  if (!q.paceText) return null
  const tone = q.pace === 'behind' ? 'bg-gold/20 text-gold-ink' : 'bg-good/15 text-good'
  return <span className={`inline-block rounded-full px-2 py-0.5 text-[11px] font-semibold whitespace-nowrap ${tone}`}>{q.paceText}</span>
}

/** A quest's bar: how far along, with a line where each milestone sits (one that's reached is a light line). */
export function QuestBar({ q, thin }: { q: QuestInfo; thin?: boolean }) {
  const lines = q.milestones.filter((m) => m.at > 0 && m.at < 100)
  return (
    <span
      className={`relative block overflow-hidden rounded-full bg-ink/[0.08] ${thin ? 'h-1.5' : 'h-2.5'}`}
      role="progressbar"
      aria-valuemin={0}
      aria-valuemax={100}
      aria-valuenow={q.percent}
      aria-label={`${q.name}: ${q.percent}% of the way`}
    >
      <span className="block h-full rounded-full bg-primary transition-[width]" style={{ width: `${q.percent}%` }} />
      {lines.map((m) => (
        <span key={m.id} aria-hidden className={`absolute inset-y-0 w-0.5 -translate-x-1/2 ${m.done ? 'bg-surface/70' : 'bg-ink/30'}`} style={{ left: `${m.at}%` }} />
      ))}
    </span>
  )
}

/** What's next, in a few words: where the money is, or the next milestone. */
function nextLine(q: QuestInfo) {
  if (q.done) return q.doneOn ? `Done ${dateText(q.doneOn)}` : 'Done'
  if (q.progress) return q.progress
  const next = q.milestones.find((m) => !m.done)
  return next ? `Next: ${next.title}${next.due ? `, ${dateText(next.due)}` : ''}` : null
}

/** A quest in a list: its icon, name, bar and where it stands. Opens its page. */
export function QuestRow({ q, compact }: { q: QuestInfo; compact?: boolean }) {
  const line = nextLine(q)
  return (
    <a href={`#/quests/quest/${q.id}`} className={`flex items-center gap-3 ${compact ? 'px-5 py-3' : 'rounded-3xl neu p-4'}`}>
      <span className="w-7 shrink-0">{questIcon(q)}</span>
      <span className="min-w-0 flex-1">
        <span className="flex items-baseline justify-between gap-2">
          <span className={`truncate text-sm font-semibold ${q.done ? 'text-ink-soft' : ''}`}>{q.name}</span>
          <span className="shrink-0 text-xs text-ink-soft tabular-nums">{q.percent}%</span>
        </span>
        <span className="mt-1.5 block">
          <QuestBar q={q} thin={compact} />
        </span>
        {!compact && line && <span className="mt-1.5 block truncate text-xs text-ink-soft">{line}</span>}
      </span>
    </a>
  )
}

// ---- One quest ----

/** The roadmap (plan 5.3): its milestones on a line from the day it started to its target, with today marked. */
function Roadmap({ q, today }: { q: QuestInfo; today: string }) {
  const dated = q.milestones.filter((m) => m.due)
  const last = [q.targetDate, ...dated.map((m) => m.due!)].filter(Boolean).sort().at(-1) ?? addDays(q.startedOn, 30)
  const start = q.startedOn < last ? q.startedOn : addDays(last, -30)
  const day = (iso: string) => Date.parse(iso)
  const at = (iso: string) => Math.min(100, Math.max(0, ((day(iso) - day(start)) / (day(last) - day(start))) * 100))
  if (q.kind === 'payperiod' || (dated.length === 0 && !q.targetDate)) return null
  return (
    <div className="px-5 pt-2 pb-3" aria-hidden>
      <div className="relative mx-2 h-6">
        <span className="absolute inset-x-0 top-1/2 h-0.5 -translate-y-1/2 rounded bg-ink/15" />
        <span className="absolute top-1/2 left-0 h-0.5 -translate-y-1/2 rounded bg-primary" style={{ width: `${at(today < last ? today : last)}%` }} />
        {today >= start && today <= last && <span className="absolute top-0 h-6 w-0.5 -translate-x-1/2 rounded bg-gold" style={{ left: `${at(today)}%` }} />}
        {dated.map((m) => {
          const late = !m.done && m.due! < today
          return (
            <span
              key={m.id}
              title={`${m.title}, ${dateText(m.due!)}`}
              className={`absolute top-1/2 size-3.5 -translate-x-1/2 -translate-y-1/2 rounded-full border-2 ${
                m.done ? 'border-primary bg-primary' : late ? 'border-gold bg-surface' : 'border-ink-faint bg-surface'
              }`}
              style={{ left: `${at(m.due!)}%` }}
            />
          )
        })}
      </div>
      <div className="mt-1 flex justify-between text-[11px] text-ink-soft">
        <span>Started {dateText(start)}</span>
        {today >= start && today <= last && <span className="font-semibold text-gold-ink">Today</span>}
        <span>{q.targetDate ? `Target ${dateText(q.targetDate)}` : dateText(last)}</span>
      </div>
    </div>
  )
}

/** The little celebration when a quest is done: the cat, pleased. */
function Celebrate({ name, onClose }: { name: string; onClose: () => void }) {
  useEffect(() => {
    const t = setTimeout(onClose, 4000)
    return () => clearTimeout(t)
  }, [onClose])
  return createPortal(
    <div role="status" className="fixed inset-0 z-40 grid place-items-center bg-slate-900/40 p-6" onClick={onClose}>
      <div className="animate-rise-in w-full max-w-xs rounded-3xl bg-surface p-6 text-center shadow-lg">
        <img src="/brand/cat-plenty.png" alt="" className="mx-auto w-36" />
        <p className="mt-3 text-lg font-bold">Quest complete!</p>
        <p className="mt-1 text-sm text-ink-soft">{name}</p>
      </div>
    </div>,
    document.body,
  )
}

/** A round box to tick, or a still one for a step that ticks itself off. */
function TickBox({ done, label, busy, onTick }: { done: boolean; label: string; busy?: boolean; onTick?: () => void }) {
  const box = (
    <span className={`grid size-7 shrink-0 place-items-center rounded-full border-2 ${done ? 'border-primary bg-primary text-primary-ink' : 'border-ink-faint'}`}>
      {done && (
        <svg viewBox="0 0 20 20" className="size-4" fill="none" stroke="currentColor" strokeWidth="2.6" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
          <path d="m5 10.5 3.2 3.2L15 6.5" />
        </svg>
      )}
    </span>
  )
  return onTick ? (
    <button type="button" onClick={onTick} disabled={busy} aria-label={done ? `Not done: ${label}` : `Done: ${label}`} className="disabled:opacity-50">
      {box}
    </button>
  ) : (
    <span aria-label={done ? 'Done' : 'Not yet'}>{box}</span>
  )
}

/** A quest's task: tick it off, or open it to change it. */
function TaskLine({ t, today, busy, onTick }: { t: Todo; today: string; busy: boolean; onTick?: () => void }) {
  const late = !t.done && !!t.due && t.due < today
  const repeat = t.repeat !== 'none' ? 'Repeats' : null
  const when = t.due ? (late ? `Was due ${dateText(t.due)}` : dateText(t.due)) : null
  const detail = [when, repeat].filter(Boolean).join(' · ')
  const body = (
    <>
      <span className={`block ${t.done ? 'text-ink-soft line-through' : ''}`}>{t.title}</span>
      {detail && <span className={`block text-xs ${late ? 'font-semibold text-gold-ink' : 'text-ink-soft'}`}>{detail}</span>}
    </>
  )
  return (
    <li className="flex items-center gap-3 py-2.5 pr-5 pl-9 text-sm">
      <TickBox done={t.done} label={t.title} busy={busy} onTick={onTick} />
      {t.auto ? <span className="min-w-0 flex-1">{body}</span> : <a href={`#/quests/todo/${t.id}`} className="min-w-0 flex-1">{body}</a>}
    </li>
  )
}

/** A milestone: the ribbon, its name and day, and a box to tick when it has no tasks to tick it. */
function MilestoneLine({ m, today, busy, onTick, onEdit }: { m: MilestoneInfo; today: string; busy: boolean; onTick?: () => void; onEdit?: () => void }) {
  const late = !m.done && !!m.due && m.due < today
  const when = m.done && m.doneOn ? `Reached ${dateText(m.doneOn)}` : m.due ? (late ? `Was due ${dateText(m.due)}` : dateText(m.due)) : null
  return (
    <li className="flex items-center gap-3 px-5 py-3 text-sm">
      <span className={`w-7 shrink-0 ${m.done ? '' : 'opacity-60 grayscale'}`}>{icons.milestone}</span>
      <span className="min-w-0 flex-1">
        <span className="block font-semibold">{m.title}</span>
        {when && <span className={`block text-xs ${late ? 'font-semibold text-gold-ink' : 'text-ink-soft'}`}>{when}</span>}
      </span>
      {onEdit && (
        <button type="button" onClick={onEdit} className={smallBtn}>
          Edit
        </button>
      )}
      {onTick ? <TickBox done={m.done} label={m.title} busy={busy} onTick={onTick} /> : m.done && <TickBox done label={m.title} />}
    </li>
  )
}

/**
 * A quest's page: why, the bar and roadmap, then what it's made of. A quest you made: each milestone with its tasks, the
 * tasks under none, and adding either. A savings or debt quest: its milestones, which tick themselves off. A pay
 * period quest: the paycheck's steps.
 */
export function QuestScreen({ id, onSignedOut }: { id: string; onSignedOut: () => void }) {
  const [q, setQ] = useState<QuestInfo | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [gone, setGone] = useState(false)
  const [busy, setBusy] = useState(false)
  const [editing, setEditing] = useState<MilestoneInfo | 'new' | null>(null)
  const [goal, setGoal] = useState<SavingsSummary | null>(null)
  const [party, setParty] = useState(false)
  const [today] = useState(() => isoDay(new Date()))

  const fail = useCallback(
    (e: unknown) => {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      if (e instanceof ApiError && e.status === 404) return setGone(true)
      setError(message(e))
    },
    [onSignedOut],
  )
  const load = useCallback(() => questsApi.quest(id).then(setQ).catch(fail), [id, fail])
  useEffect(() => {
    void load()
  }, [load])
  useResume(load)

  async function run(act: () => Promise<unknown>) {
    setBusy(true)
    try {
      const was = q?.done
      await act()
      const next = await questsApi.quest(id)
      setQ(next)
      if (!was && next.done && next.kind === 'manual') setParty(true)
      setError(null)
    } catch (e) {
      fail(e)
    } finally {
      setBusy(false)
    }
  }

  async function remove() {
    if (!q) return
    const what = q.kind === 'savings' ? `Delete ${q.name}? Its savings goal goes too.` : `Delete ${q.name}${q.tasks.length ? ' and its tasks' : ''}?`
    if (!(await ask(what, { yes: 'Delete', danger: true }))) return
    setBusy(true)
    try {
      await questsApi.removeQuest(q.id)
      window.location.hash = '#/quests'
    } catch (e) {
      fail(e)
      setBusy(false)
    }
  }

  async function editGoal() {
    try {
      setGoal(await savingsApi.summary())
    } catch (e) {
      fail(e)
    }
  }

  if (gone)
    return (
      <Page>
        <PageHeader title="Quest" back={QUESTS_BACK} />
        <p className="mt-6 text-sm text-ink-soft">That quest isn’t here anymore.</p>
      </Page>
    )

  const tick = (t: Todo) => () => void run(() => (t.done ? questsApi.undo(t.id) : questsApi.done(t.id)))
  const loose = q ? q.tasks.filter((t) => !t.milestoneId || !q.milestones.some((m) => m.id === t.milestoneId)) : []
  const savingsGoal = goal?.goals.find((g) => g.id === q?.savingsGoalId)
  return (
    <Page>
      <PageHeader
        title={q?.name ?? 'Quest'}
        back={QUESTS_BACK}
        action={
          q?.kind === 'manual' || q?.kind === 'debt' ? (
            <a href={`#/quests/quest/${q.id}/edit`} className={smallBtn}>
              Edit
            </a>
          ) : q?.kind === 'savings' ? (
            <button type="button" className={smallBtn} onClick={() => void editGoal()}>
              Edit goal
            </button>
          ) : undefined
        }
      />
      {error && <ErrorNotice message={error} />}
      {!q && !error && <Loading shape="list" />}
      {q && (
        <>
          <Card>
            <div className="p-5">
              <div className="flex items-center justify-between gap-2">
                <span className="flex items-center gap-2">
                  <span className="w-7 shrink-0">{questIcon(q)}</span>
                  <span className="text-[11px] font-semibold tracking-wide text-ink-soft uppercase">{kindText[q.kind]}</span>
                </span>
                <PacePill q={q} />
              </div>
              {/* A long name is cut short in the header: here it's whole. */}
              {q.name.length > 22 && <p className="mt-2 font-semibold">{q.name}</p>}
              {q.why && <p className="mt-2 text-sm">{q.why}</p>}
              <div className="mt-3">
                <QuestBar q={q} />
              </div>
              <p className="mt-1.5 text-xs text-ink-soft">
                {q.percent}% of the way{q.progress ? ` · ${q.progress}` : ''}
                {q.done && q.doneOn ? ` · done ${dateText(q.doneOn)}` : ''}
              </p>
              {q.kind === 'debt' && (
                <a href="#/more/accounts" className="mt-2 inline-block text-xs font-semibold text-accent">
                  Open Accounts
                </a>
              )}
            </div>
            <Roadmap q={q} today={today} />
          </Card>

          {q.kind === 'payperiod' && q.current && q.payDate && (
            <section className="mt-6">
              <h2 className="mb-2 px-2 text-sm font-semibold text-ink-soft">Steps for this paycheck</h2>
              <p className="mb-3 px-2 text-xs text-ink-soft">These tick themselves off as your accounts show the money moving.</p>
              <PayCheckTasks payDate={q.payDate} onSignedOut={onSignedOut} onChanged={() => void load()} />
            </section>
          )}

          {q.kind === 'payperiod' && !q.current && (
            <Group title="Steps">
              <p className="px-5 pt-4 text-xs text-ink-soft">The next paycheck has come, so tick off what’s left here as you do it.</p>
              <ul className="divide-y divide-ink/[0.07]">
                {q.tasks.map((t) => (
                  <TaskLine key={t.id} t={{ ...t, auto: true }} today={today} busy={busy} onTick={tick(t)} />
                ))}
              </ul>
            </Group>
          )}

          {(q.kind === 'savings' || q.kind === 'debt') && (
            <Group title="Milestones">
              <ul className="divide-y divide-ink/[0.07]">
                {q.milestones.map((m) => (
                  <MilestoneLine key={m.id} m={m} today={today} busy={busy} />
                ))}
              </ul>
              <p className="px-5 pb-4 text-xs text-ink-soft">
                These tick themselves off as your {q.kind === 'savings' ? 'savings grow' : 'balance comes down'}, and stay ticked.
              </p>
            </Group>
          )}

          {q.kind === 'manual' && (
            <>
              {q.milestones.map((m) => {
                const mine = q.tasks.filter((t) => t.milestoneId === m.id)
                return (
                  <Group key={m.id}>
                    <ul className="divide-y divide-ink/[0.07]">
                      <MilestoneLine
                        m={m}
                        today={today}
                        busy={busy}
                        onTick={m.tasks === 0 ? () => void run(() => (m.done ? questsApi.untickMilestone(m.id) : questsApi.tickMilestone(m.id))) : undefined}
                        onEdit={() => setEditing(m)}
                      />
                      {mine.map((t) => (
                        <TaskLine key={t.id} t={t} today={today} busy={busy} onTick={tick(t)} />
                      ))}
                    </ul>
                    <AddTask href={`#/quests/todo/new?quest=${q.id}&milestone=${m.id}`} />
                  </Group>
                )
              })}
              <Group title={q.milestones.length ? 'Other tasks' : 'Tasks'}>
                {loose.length === 0 && (
                  <p className="px-5 pt-4 text-sm text-ink-soft">{q.milestones.length ? 'Tasks that aren’t under a milestone go here.' : 'Add the tasks it takes.'}</p>
                )}
                <ul className="divide-y divide-ink/[0.07]">
                  {loose.map((t) => (
                    <TaskLine key={t.id} t={t} today={today} busy={busy} onTick={tick(t)} />
                  ))}
                </ul>
                <AddTask href={`#/quests/todo/new?quest=${q.id}`} />
              </Group>
              <div className="mt-3">
                <button type="button" className={smallBtn} onClick={() => setEditing('new')} disabled={q.milestones.length >= 20}>
                  Add a milestone
                </button>
              </div>
            </>
          )}

          <div className="mt-6 space-y-3">
            {q.kind === 'manual' && (
              <Button kind={q.done ? 'secondary' : 'primary'} disabled={busy} onClick={() => void run(() => (q.done ? questsApi.reopen(q.id) : questsApi.finish(q.id)))}>
                {q.done ? 'Not finished yet' : 'Finish quest'}
              </Button>
            )}
            {q.canDelete && (
              <Button kind="secondary" onClick={() => void remove()} disabled={busy}>
                <span className="text-danger">Delete</span>
              </Button>
            )}
          </div>

          {editing && (
            <MilestoneSheet
              m={editing === 'new' ? null : editing}
              onClose={() => setEditing(null)}
              onSave={(input) => {
                const target = editing
                setEditing(null)
                void run(() => (target === 'new' ? questsApi.addMilestone(q.id, input) : questsApi.updateMilestone(target.id, input)))
              }}
              onDelete={
                editing === 'new'
                  ? undefined
                  : () => {
                      const target = editing
                      setEditing(null)
                      void run(() => questsApi.removeMilestone(target.id))
                    }
              }
            />
          )}
          {goal && savingsGoal && (
            <GoalSheet
              goal={savingsGoal}
              accounts={goal.accounts}
              onClose={() => setGoal(null)}
              onSave={(f) => {
                setGoal(null)
                void run(() => savingsApi.updateGoal(savingsGoal.id, f))
              }}
            />
          )}
          {party && <Celebrate name={q.name} onClose={() => setParty(false)} />}
        </>
      )}
    </Page>
  )
}

function Group({ title, children }: { title?: string; children: ReactNode }) {
  return (
    <section className="mt-6">
      {title && <h2 className="mb-2 px-2 text-sm font-semibold text-ink-soft">{title}</h2>}
      <Card>{children}</Card>
    </section>
  )
}

function AddTask({ href }: { href: string }) {
  return (
    <a href={href} className="flex items-center gap-3 border-t border-ink/[0.07] py-3 pr-5 pl-9 text-sm font-semibold text-accent">
      <span className="grid size-7 place-items-center text-lg leading-none">+</span>
      Add a task
    </a>
  )
}

/** Add or change a milestone: a name and, if it has one, its day. */
function MilestoneSheet({ m, onClose, onSave, onDelete }: { m: MilestoneInfo | null; onClose: () => void; onSave: (input: { title: string; due: string | null }) => void; onDelete?: () => void }) {
  const [title, setTitle] = useState(m?.title ?? '')
  const [due, setDue] = useState(m?.due ?? '')
  return createPortal(
    <div className="fixed inset-0 z-30 flex items-end justify-center bg-slate-900/40" onClick={onClose}>
      <form
        role="dialog"
        aria-modal="true"
        aria-labelledby="milestone-h"
        onClick={(e) => e.stopPropagation()}
        onSubmit={(e) => {
          e.preventDefault()
          if (title.trim()) onSave({ title: title.trim(), due: due || null })
        }}
        className={sheetCls}
      >
        <div className="flex items-center justify-between gap-3">
          <h2 id="milestone-h" className="text-lg font-semibold">
            {m ? 'Milestone' : 'Add a milestone'}
          </h2>
          <button type="button" onClick={onClose} className="rounded-full bg-ink/[0.07] px-3 py-1.5 text-xs font-semibold">
            Close
          </button>
        </div>
        <Field label="Name">
          <input className={fieldCls} value={title} maxLength={80} onChange={(e) => setTitle(e.target.value)} required autoFocus />
        </Field>
        <div className="mt-4">
          <span className={labelCls}>Day</span>
          <div className="mt-1 flex items-center gap-2">
            <DateField label="Milestone day" placeholder="No day" value={due} onChange={setDue} />
            {due && (
              <button type="button" className={smallBtn} onClick={() => setDue('')}>
                No day
              </button>
            )}
          </div>
        </div>
        {m && m.tasks > 0 && <p className="mt-3 text-xs text-ink-soft">It ticks itself off once its {m.tasks === 1 ? 'task is' : `${m.tasks} tasks are`} done.</p>}
        <div className="mt-5 space-y-3">
          <Button type="submit">{m ? 'Save' : 'Add'}</Button>
          {onDelete && (
            <Button kind="secondary" onClick={onDelete}>
              <span className="text-danger">Delete{m && m.tasks > 0 ? ' (its tasks stay)' : ''}</span>
            </Button>
          )}
        </div>
      </form>
    </div>,
    document.body,
  )
}

// ---- Create New Quest ----

const choices: { kind: 'savings' | 'debt' | 'manual'; title: string; text: string; icon: ReactNode }[] = [
  { kind: 'savings', title: 'Savings Quest', text: 'Save up for something. It tracks itself from your savings, with a milestone every 20%.', icon: icons.savings },
  { kind: 'debt', title: 'Debt Payoff Quest', text: 'Pay off a card or loan. It tracks itself as the balance comes down.', icon: icons.debt },
  { kind: 'manual', title: 'Your own quest', text: 'Any goal: your own milestones and the tasks it takes.', icon: icons.quests },
]

/**
 * Create New Quest (DECISIONS.md 420): first what kind, then its own setup. Savings: a savings goal (its quest comes
 * with it). Debt: which card or loan. Your own: a name, why, a target day and milestones.
 */
export function NewQuest({ kind, debtId, onSignedOut }: { kind: string | undefined; debtId: string | null; onSignedOut: () => void }) {
  if (kind === 'manual') return <QuestForm id="new" onSignedOut={onSignedOut} />
  if (kind === 'savings') return <NewSavingsQuest onSignedOut={onSignedOut} />
  if (kind === 'debt') return <NewDebtQuest debtId={debtId} onSignedOut={onSignedOut} />
  return (
    <Page>
      <PageHeader title="Create New Quest" back={QUESTS_BACK} />
      <ul className="space-y-3">
        {choices.map((c) => (
          <li key={c.kind}>
            <a href={`#/quests/new/${c.kind}`} className="flex items-center gap-4 rounded-3xl neu p-4">
              <span className="w-9 shrink-0 [&_svg]:size-9">{c.icon}</span>
              <span className="min-w-0 flex-1">
                <span className="block font-semibold">{c.title}</span>
                <span className="mt-0.5 block text-xs text-ink-soft">{c.text}</span>
              </span>
            </a>
          </li>
        ))}
      </ul>
    </Page>
  )
}

const NEW_BACK = { href: '#/quests/new', label: 'New Quest' }

/** A Savings Quest: the savings goal's form, and then its quest. */
function NewSavingsQuest({ onSignedOut }: { onSignedOut: () => void }) {
  const [s, setS] = useState<SavingsSummary | null>(null)
  const [error, setError] = useState<string | null>(null)
  const fail = useCallback(
    (e: unknown) => {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(message(e))
    },
    [onSignedOut],
  )
  useEffect(() => {
    savingsApi.summary().then(setS).catch(fail)
  }, [fail])
  return (
    <Page>
      <PageHeader title="Savings Quest" back={NEW_BACK} />
      {error && <ErrorNotice message={error} />}
      {!s && !error && <Loading />}
      {s && (
        <GoalSheet
          goal={null}
          accounts={s.accounts}
          onClose={() => (window.location.hash = '#/quests/new')}
          onSave={(f) =>
            void savingsApi
              .addGoal(f)
              .then((g) => questsApi.addAuto('savings', g.id))
              .then((q) => started(q.id))
              .catch(fail)
          }
        />
      )}
    </Page>
  )
}

/** A Debt Payoff Quest: pick the card or loan (or the one Accounts sent), then start. */
function NewDebtQuest({ debtId, onSignedOut }: { debtId: string | null; onSignedOut: () => void }) {
  const [data, setData] = useState<QuestsOverview | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState<string | null>(null)
  const fail = useCallback(
    (e: unknown) => {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(message(e))
      setBusy(null)
    },
    [onSignedOut],
  )
  useEffect(() => {
    questsApi.overview().then(setData).catch(fail)
  }, [fail])

  async function start(id: string) {
    setBusy(id)
    try {
      const q = await questsApi.addAuto('debt', id)
      started(q.id)
    } catch (e) {
      fail(e)
    }
  }

  const list = data ? [...data.suggestions].sort((a, b) => Number(b.id === debtId) - Number(a.id === debtId)) : []
  return (
    <Page>
      <PageHeader title="Debt Payoff Quest" back={NEW_BACK} />
      {error && <ErrorNotice message={error} />}
      {!data && !error && <Loading shape="list" />}
      {data && (
        <>
          <p className="mb-3 px-2 text-sm text-ink-soft">Pick what to pay off. Its milestones come every 20% of the balance, dated from your payoff plan.</p>
          {list.length === 0 ? (
            <Card>
              <p className="px-5 py-4 text-sm text-ink-soft">Nothing’s owed on a card or loan without a quest going for it.</p>
            </Card>
          ) : (
            <Card>
              <ul className="divide-y divide-ink/[0.07]">
                {list.map((s) => (
                  <li key={s.id} className={`flex items-center gap-3 px-5 py-3 text-sm ${s.id === debtId ? 'bg-primary/5' : ''}`}>
                    <span className="w-7 shrink-0">{icons.debt}</span>
                    <span className="min-w-0 flex-1">
                      <span className="block font-semibold">{s.name}</span>
                      <span className="block text-xs text-ink-soft">{s.detail}</span>
                    </span>
                    <button type="button" className={smallBtnOn} disabled={busy !== null} onClick={() => void start(s.id)}>
                      Start
                    </button>
                  </li>
                ))}
              </ul>
            </Card>
          )}
        </>
      )}
    </Page>
  )
}

// ---- Your own quest: start or change it ----

type Form = { name: string; why: string; target: string; steps: { title: string; due: string }[] }

/** Start a quest of your own (a name, why it matters, a target day, and its milestones), or change one; a debt quest's name and why. */
export function QuestForm({ id, onSignedOut }: { id: string; onSignedOut: () => void }) {
  const isNew = id === 'new'
  const [form, setForm] = useState<Form | null>(isNew ? { name: '', why: '', target: '', steps: [{ title: '', due: '' }] } : null)
  const [kind, setKind] = useState<QuestInfo['kind']>('manual')
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [today] = useState(() => isoDay(new Date()))
  const set = (p: Partial<Form>) => setForm((f) => (f ? { ...f, ...p } : f))

  useEffect(() => {
    if (isNew) return
    questsApi
      .quest(id)
      .then((q) => {
        setKind(q.kind)
        setForm({ name: q.name, why: q.why ?? '', target: q.targetDate ?? '', steps: [] })
      })
      .catch((e: unknown) => {
        if (e instanceof ApiError && e.status === 401) return onSignedOut()
        setError(message(e))
      })
  }, [id, isNew, onSignedOut])

  async function save(ev: FormEvent) {
    ev.preventDefault()
    if (!form) return
    const input: QuestInput = {
      name: form.name,
      why: form.why || null,
      targetDate: kind === 'manual' ? form.target || null : null,
      milestones: isNew ? form.steps.filter((s) => s.title.trim()).map((s) => ({ title: s.title.trim(), due: s.due || null })) : undefined,
    }
    setBusy(true)
    try {
      const q = isNew ? await questsApi.addQuest(input) : await questsApi.updateQuest(id, input)
      if (isNew) started(q.id)
      else window.location.hash = `#/quests/quest/${q.id}`
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(message(e))
      setBusy(false)
    }
  }

  return (
    <Page>
      <PageHeader title={isNew ? 'Your own quest' : 'Edit quest'} back={isNew ? NEW_BACK : { href: `#/quests/quest/${id}`, label: form?.name || 'Quest' }} />
      {error && <ErrorNotice message={error} />}
      {!form && !error && <Loading shape="list" />}
      {form && (
        <form onSubmit={(e) => void save(e)}>
          <Card>
            <div className="p-5">
              <Field label="Name">
                <input className={fieldCls} value={form.name} maxLength={80} placeholder="Run a 10K" onChange={(e) => set({ name: e.target.value })} required />
              </Field>
              <Field label="Why it matters">
                <textarea className={`${fieldCls} min-h-20`} value={form.why} maxLength={300} onChange={(e) => set({ why: e.target.value })} />
              </Field>
              {kind === 'manual' && (
                <div className="mt-4">
                  <span className={labelCls}>Target day</span>
                  <div className="mt-1 flex items-center gap-2">
                    <DateField label="Target day" placeholder="No target day" value={form.target} min={isNew ? today : undefined} onChange={(v) => set({ target: v })} />
                    {form.target && (
                      <button type="button" className={smallBtn} onClick={() => set({ target: '' })}>
                        None
                      </button>
                    )}
                  </div>
                </div>
              )}
            </div>
          </Card>
          {isNew && (
            <section className="mt-6">
              <h2 className="mb-2 px-2 text-sm font-semibold text-ink-soft">Milestones</h2>
              <Card>
                <div className="space-y-3 p-5">
                  {form.steps.map((s, i) => (
                    <div key={i} className="flex gap-2">
                      <input
                        className={`${fieldCls} mt-0! min-w-0 flex-1`}
                        aria-label={`Milestone ${i + 1}`}
                        placeholder={i === 0 ? 'Run 2 miles without stopping' : 'Next step'}
                        value={s.title}
                        maxLength={80}
                        onChange={(e) => set({ steps: form.steps.map((x, j) => (j === i ? { ...x, title: e.target.value } : x)) })}
                      />
                      <span className="w-36 shrink-0">
                        <DateField
                          label={`Milestone ${i + 1} day`}
                          placeholder="Day"
                          value={s.due}
                          onChange={(v) => set({ steps: form.steps.map((x, j) => (j === i ? { ...x, due: v } : x)) })}
                        />
                      </span>
                    </div>
                  ))}
                  <button type="button" className={smallBtn} onClick={() => set({ steps: [...form.steps, { title: '', due: '' }] })} disabled={form.steps.length >= 20}>
                    Add another
                  </button>
                  <p className="text-xs text-ink-soft">You can add the tasks for each milestone once it’s started.</p>
                </div>
              </Card>
            </section>
          )}
          <div className="mt-6">
            <Button type="submit" disabled={busy}>
              {isNew ? 'Start' : 'Save'}
            </Button>
          </div>
        </form>
      )}
    </Page>
  )
}
