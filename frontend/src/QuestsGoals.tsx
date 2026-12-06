import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { createPortal } from 'react-dom'
import { ApiError, questsApi, type LevelInfo, type MilestoneInfo, type QuestInfo, type QuestInput, type QuestsOverview } from './api'
import { ask } from './confirm'
import { addDays, isoDay, shortDay } from './days'
import { QUESTS_BACK } from './nav'
import { useResume } from './offline'
import { fieldCls, labelCls } from './pets'
import { Chips, Field } from './PetsParts'
import { Button, Card, DateField, ErrorNotice, Loading, Page, PageHeader, Remember, Sections, sheetCls, smallBtn, smallBtnOn } from './ui'

// Smooth Quests' goals (plan 5.3, DECISIONS.md 387–389): quests with milestones and a roadmap, habits with a streak,
// quests from Budget that tick themselves off, and light points and levels.

const message = (e: unknown) => (e instanceof Error ? e.message : 'Something went wrong.')

const kindText: Record<QuestInfo['kind'], string> = { custom: 'Quest', habit: 'Habit', savings: 'From Savings', payoff: 'From Debt' }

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

export function Bar({ percent, label }: { percent: number; label: string }) {
  return (
    <span className="block h-2 overflow-hidden rounded-full bg-ink/[0.08]" role="progressbar" aria-valuemin={0} aria-valuemax={100} aria-valuenow={percent} aria-label={label}>
      <span className="block h-full rounded-full bg-primary transition-[width]" style={{ width: `${percent}%` }} />
    </span>
  )
}

/** Your level and points, with how far to the next level. */
export function LevelCard({ level }: { level: LevelInfo }) {
  const span = level.nextLevelXp - level.levelStartXp
  const into = level.xp - level.levelStartXp
  return (
    <Card className="mt-4">
      <div className="p-5">
        <div className="flex items-baseline justify-between gap-3">
          <span className="text-lg font-bold">Level {level.level}</span>
          <span className="text-xs font-semibold text-ink-soft tabular-nums">{level.xp.toLocaleString()} XP</span>
        </div>
        <div className="mt-2">
          <Bar percent={Math.round((100 * into) / span)} label={`${into} of ${span} points to level ${level.level + 1}`} />
        </div>
        <p className="mt-1.5 text-xs text-ink-soft">
          {level.nextLevelXp - level.xp} XP to level {level.level + 1}. Points for to-dos, check-ins, milestones and quests done.
        </p>
      </div>
    </Card>
  )
}

/**
 * The Quests tab: your level, each quest with its progress and pace, ways to start one, and quests Budget can start in a
 * tap. Finished ones wait at the bottom.
 */
export function QuestsList({ onSignedOut }: { onSignedOut: () => void }) {
  const [data, setData] = useState<QuestsOverview | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState<string | null>(null)

  const fail = useCallback(
    (e: unknown) => {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(message(e))
    },
    [onSignedOut],
  )
  const load = useCallback(
    () =>
      questsApi
        .overview()
        .then((d) => {
          setData(d)
          setError(null)
        })
        .catch(fail),
    [fail],
  )
  useEffect(() => {
    void load()
  }, [load])
  useResume(load)

  async function start(kind: 'savings' | 'payoff', id: string) {
    setBusy(id)
    try {
      const q = await questsApi.addAuto(kind, id)
      window.location.hash = `#/quests/quest/${q.id}`
    } catch (e) {
      fail(e)
      setBusy(null)
    }
  }

  if (error && !data) return <ErrorNotice message={error} onRetry={() => void load()} />
  if (!data) return <Loading shape="list" id="quests.list" />
  const open = data.quests.filter((q) => !q.done)
  const done = data.quests.filter((q) => q.done)
  return (
    <Remember id="quests.list">
      {error && <ErrorNotice message={error} />}
      <LevelCard level={data.level} />
      <section className="mt-6">
        <h2 className="mb-2 px-2 text-sm font-semibold text-ink-soft">Your quests</h2>
        {open.length === 0 ? (
          <Card>
            <p className="px-5 py-4 text-sm text-ink-soft">No quests going. Start one below: a goal with milestones, a habit, or one from your budget.</p>
          </Card>
        ) : (
          <div className="space-y-3">
            {open.map((q) => (
              <QuestCard key={q.id} q={q} />
            ))}
          </div>
        )}
        <div className="mt-4 flex flex-wrap gap-2">
          <a href="#/quests/quest/new?kind=custom" className={smallBtnOn}>
            Start a quest
          </a>
          <a href="#/quests/quest/new?kind=habit" className={smallBtn}>
            Start a habit
          </a>
        </div>
      </section>
      {data.suggestions.length > 0 && (
        <section className="mt-6">
          <h2 className="mb-2 px-2 text-sm font-semibold text-ink-soft">From your budget</h2>
          <Card>
            <ul className="divide-y divide-ink/[0.07]">
              {data.suggestions.map((s) => (
                <li key={s.id} className="flex items-center gap-3 px-5 py-3 text-sm">
                  <span className="min-w-0 flex-1">
                    <span className="block font-semibold">{s.name}</span>
                    <span className="block text-xs text-ink-soft">
                      {s.detail} · milestones at 25, 50, 75 and 100%, ticked off from your {s.kind === 'savings' ? 'savings' : 'balance'}
                    </span>
                  </span>
                  <button type="button" className={smallBtnOn} disabled={busy !== null} onClick={() => void start(s.kind, s.id)}>
                    Start
                  </button>
                </li>
              ))}
            </ul>
          </Card>
        </section>
      )}
      <Sections open={0} sections={done.length ? [{ key: 'done', label: 'Finished', items: done }] : []}>
        {(items) => (
          <div className="space-y-3">
            {items.map((q) => (
              <QuestCard key={q.id} q={q} />
            ))}
          </div>
        )}
      </Sections>
    </Remember>
  )
}

/** A quest in the list: its kind, name, progress bar, pace, and what's next. */
function QuestCard({ q }: { q: QuestInfo }) {
  const next = q.milestones.find((m) => !m.done)
  const line = q.habit
    ? `${q.habit.thisWeek} of ${q.habit.perWeek} this week · ${q.habit.streak}-week streak`
    : q.progress ?? (next ? `Next: ${next.title}${next.due ? `, ${dateText(next.due)}` : ''}` : q.done && q.doneOn ? `Done ${dateText(q.doneOn)}` : null)
  return (
    <a href={`#/quests/quest/${q.id}`} className="block rounded-3xl neu p-4">
      <span className="flex items-center justify-between gap-2">
        <span className="text-[11px] font-semibold tracking-wide text-ink-soft uppercase">{kindText[q.kind]}</span>
        <PacePill q={q} />
      </span>
      <span className={`mt-1 block font-semibold ${q.done ? 'text-ink-soft' : ''}`}>{q.name}</span>
      <span className="mt-2 block">
        <Bar percent={q.percent} label={`${q.percent}% of the way`} />
      </span>
      {line && <span className="mt-1.5 block truncate text-xs text-ink-soft">{line}</span>}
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
  if (dated.length === 0 && !q.targetDate) return null
  return (
    <div className="px-5 pt-5 pb-3" aria-hidden>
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

/** The little celebration when a quest is done: the tabby, pleased, and the points. */
function Celebrate({ name, onClose }: { name: string; onClose: () => void }) {
  useEffect(() => {
    const t = setTimeout(onClose, 4000)
    return () => clearTimeout(t)
  }, [onClose])
  return createPortal(
    <div role="status" className="fixed inset-0 z-40 grid place-items-center bg-slate-900/40 p-6" onClick={onClose}>
      <div className="animate-rise-in w-full max-w-xs rounded-3xl bg-surface p-6 text-center shadow-lg">
        <img src="/brand/cat-plenty.png" alt="" className="mx-auto w-28" />
        <p className="mt-3 text-lg font-bold">Quest complete!</p>
        <p className="mt-1 text-sm text-ink-soft">{name}</p>
        <p className="mt-3 text-sm font-semibold text-gold-ink">+100 XP</p>
      </div>
    </div>,
    document.body,
  )
}

/** A quest's page: why, the roadmap, its milestones (or a habit's check-ins), and finishing or deleting it. */
export function QuestScreen({ id, onSignedOut }: { id: string; onSignedOut: () => void }) {
  const [q, setQ] = useState<QuestInfo | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [gone, setGone] = useState(false)
  const [busy, setBusy] = useState(false)
  const [editing, setEditing] = useState<MilestoneInfo | 'new' | null>(null)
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

  async function run(act: () => Promise<QuestInfo | void>) {
    setBusy(true)
    try {
      const was = q?.done
      const next = await act()
      if (next) {
        setQ(next)
        if (!was && next.done) setParty(true)
      }
      setError(null)
    } catch (e) {
      fail(e)
    } finally {
      setBusy(false)
    }
  }

  async function remove() {
    if (!q || !(await ask(`Delete ${q.name}? The points it earned stay yours.`, { yes: 'Delete', danger: true }))) return
    setBusy(true)
    try {
      await questsApi.removeQuest(q.id)
      window.location.hash = '#/quests'
    } catch (e) {
      fail(e)
      setBusy(false)
    }
  }

  if (gone)
    return (
      <Page>
        <PageHeader title="Quest" back={QUESTS_BACK} />
        <p className="mt-6 text-sm text-ink-soft">That quest isn’t here anymore.</p>
      </Page>
    )

  const auto = q?.kind === 'savings' || q?.kind === 'payoff'
  return (
    <Page>
      <PageHeader
        title={q?.name ?? 'Quest'}
        back={QUESTS_BACK}
        action={
          q && !auto ? (
            <a href={`#/quests/quest/${q.id}/edit`} className={smallBtn}>
              Edit
            </a>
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
                <span className="text-[11px] font-semibold tracking-wide text-ink-soft uppercase">{kindText[q.kind]}</span>
                <PacePill q={q} />
              </div>
              {/* A long name is cut short in the header: here it's whole. */}
              {q.name.length > 22 && <p className="mt-2 font-semibold">{q.name}</p>}
              {q.why && <p className="mt-2 text-sm">{q.why}</p>}
              <div className="mt-3">
                <Bar percent={q.percent} label={`${q.percent}% of the way`} />
              </div>
              <p className="mt-1.5 text-xs text-ink-soft">
                {q.percent}% of the way{q.progress ? ` · ${q.progress}` : ''}
                {q.done && q.doneOn ? ` · done ${dateText(q.doneOn)}` : ''}
              </p>
              {auto && (
                <a href={q.kind === 'savings' ? '#/savings' : '#/debt'} className="mt-2 inline-block text-xs font-semibold text-accent">
                  {q.kind === 'savings' ? 'Open Savings' : 'Open Debt'}
                </a>
              )}
            </div>
            <Roadmap q={q} today={today} />
          </Card>

          {q.habit ? (
            <HabitCard q={q} busy={busy} onCheckIn={(add) => void run(() => (add ? questsApi.checkIn(q.id) : questsApi.uncheckIn(q.id)))} />
          ) : (
            <section className="mt-6">
              <h2 className="mb-2 px-2 text-sm font-semibold text-ink-soft">Milestones</h2>
              <Card>
                {q.milestones.length === 0 && <p className="px-5 py-4 text-sm text-ink-soft">No milestones yet. Add the steps on the way.</p>}
                <ul className="divide-y divide-ink/[0.07]">
                  {q.milestones.map((m) => (
                    <MilestoneRow
                      key={m.id}
                      m={m}
                      today={today}
                      busy={busy}
                      onTick={m.auto ? undefined : () => void run(() => (m.done ? questsApi.untickMilestone(m.id) : questsApi.tickMilestone(m.id)))}
                      onEdit={m.auto ? undefined : () => setEditing(m)}
                    />
                  ))}
                </ul>
                {auto && <p className="px-5 pb-4 text-xs text-ink-soft">These tick themselves off as your {q.kind === 'savings' ? 'savings grow' : 'balance comes down'}, and stay ticked.</p>}
              </Card>
              {q.kind === 'custom' && (
                <div className="mt-3">
                  <button type="button" className={smallBtn} onClick={() => setEditing('new')}>
                    Add a milestone
                  </button>
                </div>
              )}
            </section>
          )}

          <div className="mt-6 space-y-3">
            {!auto && (
              <Button kind={q.done ? 'secondary' : 'primary'} disabled={busy} onClick={() => void run(() => (q.done ? questsApi.reopen(q.id) : questsApi.finish(q.id)))}>
                {q.done ? 'Not finished yet' : q.kind === 'habit' ? 'Finish habit' : 'Finish quest'}
              </Button>
            )}
            <Button kind="secondary" onClick={() => void remove()} disabled={busy}>
              <span className="text-danger">Delete</span>
            </Button>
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
          {party && <Celebrate name={q.name} onClose={() => setParty(false)} />}
        </>
      )}
    </Page>
  )
}

function MilestoneRow({ m, today, busy, onTick, onEdit }: { m: MilestoneInfo; today: string; busy: boolean; onTick?: () => void; onEdit?: () => void }) {
  const late = !m.done && !!m.due && m.due < today
  const when = m.done && m.doneOn ? `Done ${dateText(m.doneOn)}` : m.due ? (late ? `Was due ${dateText(m.due)}` : dateText(m.due)) : null
  const box = (
    <span className={`grid size-7 shrink-0 place-items-center rounded-full border-2 ${m.done ? 'border-primary bg-primary text-primary-ink' : 'border-ink-faint'}`}>
      {m.done && (
        <svg viewBox="0 0 20 20" className="size-4" fill="none" stroke="currentColor" strokeWidth="2.6" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
          <path d="m5 10.5 3.2 3.2L15 6.5" />
        </svg>
      )}
    </span>
  )
  return (
    <li className="flex items-center gap-3 px-5 py-3 text-sm">
      {onTick ? (
        <button type="button" onClick={onTick} disabled={busy} aria-label={m.done ? `Not done: ${m.title}` : `Done: ${m.title}`} className="disabled:opacity-50">
          {box}
        </button>
      ) : (
        <span aria-label={m.done ? 'Reached' : 'Not yet'}>{box}</span>
      )}
      <span className="min-w-0 flex-1">
        <span className={`block font-semibold ${m.done ? 'text-ink-soft line-through' : ''}`}>{m.title}</span>
        {when && <span className={`block text-xs ${late ? 'font-semibold text-gold-ink' : 'text-ink-soft'}`}>{when}</span>}
      </span>
      {onEdit && (
        <button type="button" onClick={onEdit} className={smallBtn}>
          Edit
        </button>
      )}
    </li>
  )
}

/** A habit: check in for today, this week so far, the streak, and every week so far as a row of dots. */
function HabitCard({ q, busy, onCheckIn }: { q: QuestInfo; busy: boolean; onCheckIn: (add: boolean) => void }) {
  const h = q.habit!
  return (
    <section className="mt-6">
      <h2 className="mb-2 px-2 text-sm font-semibold text-ink-soft">This week</h2>
      <Card>
        <div className="p-5">
          <div className="grid grid-cols-3 gap-2 text-center">
            <Stat value={`${h.thisWeek} of ${h.perWeek}`} label="this week" />
            <Stat value={`${h.streak}`} label={h.streak === 1 ? 'week streak' : 'weeks streak'} />
            <Stat value={`${h.weeksMet} of ${h.weeks}`} label="weeks met" />
          </div>
          <div className="mt-4">
            {h.checkedInToday ? (
              <Button kind="secondary" disabled={busy} onClick={() => onCheckIn(false)}>
                Done today · Undo
              </Button>
            ) : (
              <Button disabled={busy || q.done} onClick={() => onCheckIn(true)}>
                I did it today
              </Button>
            )}
          </div>
          <ol className="mt-5 flex flex-wrap gap-1.5" aria-label="Weeks so far">
            {h.weekList.map((w, i) => (
              <li
                key={w.start}
                title={`Week of ${shortDay(w.start)}: ${w.count} of ${h.perWeek}`}
                aria-label={`Week ${i + 1}: ${w.count} of ${h.perWeek}${w.met ? ', met' : ''}`}
                className={`grid size-8 place-items-center rounded-lg text-[11px] font-semibold ${w.met ? 'bg-primary text-primary-ink' : 'bg-ink/[0.07] text-ink-soft'}`}
              >
                {w.count}
              </li>
            ))}
            {Array.from({ length: Math.max(0, h.weeks - h.weekList.length) }, (_, i) => (
              <li key={`later-${i}`} aria-hidden className="size-8 rounded-lg border border-dashed border-ink/15" />
            ))}
          </ol>
        </div>
      </Card>
    </section>
  )
}

function Stat({ value, label }: { value: string; label: string }) {
  return (
    <div>
      <div className="text-lg font-bold tabular-nums">{value}</div>
      <div className="text-[11px] text-ink-soft">{label}</div>
    </div>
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
        <div className="mt-5 space-y-3">
          <Button type="submit">{m ? 'Save' : 'Add'}</Button>
          {onDelete && (
            <Button kind="secondary" onClick={onDelete}>
              <span className="text-danger">Delete</span>
            </Button>
          )}
        </div>
      </form>
    </div>,
    document.body,
  )
}

// ---- Start or change a quest ----

type Form = { name: string; why: string; target: string; perWeek: number; weeks: string; steps: { title: string; due: string }[] }

/** Start a quest (a name, why it matters, a target day, and its milestones) or a habit (times a week, for how many weeks). */
export function QuestForm({ id, kind: newKind, onSignedOut }: { id: string; kind: 'custom' | 'habit'; onSignedOut: () => void }) {
  const isNew = id === 'new'
  const [kind, setKind] = useState<'custom' | 'habit'>(newKind)
  const [form, setForm] = useState<Form | null>(isNew ? { name: '', why: '', target: '', perWeek: 3, weeks: '8', steps: [{ title: '', due: '' }] } : null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [today] = useState(() => isoDay(new Date()))
  const set = (p: Partial<Form>) => setForm((f) => (f ? { ...f, ...p } : f))

  useEffect(() => {
    if (isNew) return
    questsApi
      .quest(id)
      .then((q) => {
        setKind(q.kind === 'habit' ? 'habit' : 'custom')
        setForm({ name: q.name, why: q.why ?? '', target: q.targetDate ?? '', perWeek: q.habit?.perWeek ?? 3, weeks: String(q.habit?.weeks ?? 8), steps: [] })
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
      targetDate: kind === 'custom' ? form.target || null : null,
      kind,
      perWeek: kind === 'habit' ? form.perWeek : null,
      weeks: kind === 'habit' ? Number(form.weeks) || null : null,
      milestones: isNew && kind === 'custom' ? form.steps.filter((s) => s.title.trim()).map((s) => ({ title: s.title.trim(), due: s.due || null })) : undefined,
    }
    setBusy(true)
    try {
      const q = isNew ? await questsApi.addQuest(input) : await questsApi.updateQuest(id, input)
      window.location.hash = `#/quests/quest/${q.id}`
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(message(e))
      setBusy(false)
    }
  }

  const title = isNew ? (kind === 'habit' ? 'Start a habit' : 'Start a quest') : kind === 'habit' ? 'Edit habit' : 'Edit quest'
  return (
    <Page>
      <PageHeader title={title} back={isNew ? QUESTS_BACK : { href: `#/quests/quest/${id}`, label: form?.name || 'Quest' }} />
      {error && <ErrorNotice message={error} />}
      {!form && !error && <Loading shape="list" />}
      {form && (
        <form onSubmit={(e) => void save(e)}>
          <Card>
            <div className="p-5">
              <Field label="Name">
                <input
                  className={fieldCls}
                  value={form.name}
                  maxLength={80}
                  placeholder={kind === 'habit' ? 'Work out' : 'Run a 10K'}
                  onChange={(e) => set({ name: e.target.value })}
                  required
                />
              </Field>
              <Field label="Why it matters">
                <textarea className={`${fieldCls} min-h-20`} value={form.why} maxLength={300} onChange={(e) => set({ why: e.target.value })} />
              </Field>
              {kind === 'habit' ? (
                <>
                  <div className="mt-4">
                    <span className={labelCls}>Times a week</span>
                    <Chips
                      label="Times a week"
                      value={String(form.perWeek)}
                      onChange={(v) => set({ perWeek: Number(v) })}
                      options={[1, 2, 3, 4, 5, 6, 7].map((n) => ({ value: String(n), label: String(n) }))}
                    />
                  </div>
                  <Field label="For how many weeks">
                    <input className={fieldCls} type="number" inputMode="numeric" min={1} max={52} value={form.weeks} onChange={(e) => set({ weeks: e.target.value })} required />
                  </Field>
                  <p className="mt-2 text-xs text-ink-soft">Weeks start on Sunday. Meet the count in a week to keep your streak going.</p>
                </>
              ) : (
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
          {isNew && kind === 'custom' && (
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
