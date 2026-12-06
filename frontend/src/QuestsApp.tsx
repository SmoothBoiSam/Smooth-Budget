import { useCallback, useEffect, useRef, useState, type FormEvent } from 'react'
import { createPortal } from 'react-dom'
import { ApiError, keyId, lifeApi, questsApi, todoId, type LifeTask, type TodoRepeat } from './api'
import { ask } from './confirm'
import { addDays, dayLabel, isoDay, shortDay } from './days'
import { icons, taskIcon } from './icons'
import { HOME_BACK, QUESTS_BACK } from './nav'
import { useResume } from './offline'
import { fieldCls, labelCls } from './pets'
import { Chips, Field } from './PetsParts'
import { QuestForm, QuestScreen, QuestsList } from './QuestsGoals'
import { Button, Card, DateField, ErrorNotice, Loading, Page, PageHeader, Remember, Sections, sheetCls, smallBtn, smallBtnOn } from './ui'

const message = (e: unknown) => (e instanceof Error ? e.message : 'Something went wrong.')

/**
 * Smooth Quests (Smooth Life plan 5.3, DECISIONS.md 384–389): Current Tasks, everything waiting on you from every app,
 * with your own to-dos; and Quests, your goals with milestones, habits and points.
 */
export default function QuestsApp({ onSignedOut }: { onSignedOut: () => void }) {
  // The app's route stays 'quests' from page to page, so this follows the address itself.
  const [hash, setHash] = useState(window.location.hash)
  useEffect(() => {
    const onHash = () => setHash(window.location.hash)
    window.addEventListener('hashchange', onHash)
    return () => window.removeEventListener('hashchange', onHash)
  }, [])
  const [path, query] = hash.replace(/^#\/quests\/?/, '').split('?')
  const [page, id, sub] = path.split('/')
  if (page === 'todo' && id) return <TodoScreen key={id} id={id} onSignedOut={onSignedOut} />
  if (page === 'quest' && id === 'new')
    return <QuestForm key="new" id="new" kind={new URLSearchParams(query).get('kind') === 'habit' ? 'habit' : 'custom'} onSignedOut={onSignedOut} />
  if (page === 'quest' && id && sub === 'edit') return <QuestForm key={`edit-${id}`} id={id} kind="custom" onSignedOut={onSignedOut} />
  if (page === 'quest' && id) return <QuestScreen key={id} id={id} onSignedOut={onSignedOut} />
  return <QuestsHome onSignedOut={onSignedOut} />
}

// ---- Current Tasks ----

type Tab = 'tasks' | 'quests'
type GroupBy = 'when' | 'app'
type Who = 'all' | 'mine' | 'from' | 'for'
// Both are kept on this device, so Quests opens the way you left it.
const TAB = 'quests.tab'
const GROUP = 'quests.group'
const WHO = 'quests.who'
const loadGroup = (): GroupBy => (localStorage.getItem(GROUP) === 'app' ? 'app' : 'when')
const loadWho = (): Who => {
  const v = localStorage.getItem(WHO)
  return v === 'mine' || v === 'from' || v === 'for' ? v : 'all'
}

const apps: { source: string; label: string }[] = [
  { source: 'quests', label: 'To-dos' },
  { source: 'budget', label: 'Budget' },
  { source: 'pets', label: 'Pets' },
  { source: 'flights', label: 'Flights' },
  { source: 'people', label: 'People' },
]

const snoozeKey = (t: LifeTask) => `${t.source}:${t.key}`
const isTodo = (t: LifeTask) => t.key.startsWith('todo:')
/** Ticked right on its row: a to-do, a quest's milestone, or a habit's check-in for today. */
const tickable = (t: LifeTask) => t.source === 'quests'
/**
 * The day a task counts as due for grouping. Only to-dos and pet care can be late: Budget's dates say when something
 * came (a payday, a pay stub), so a past one is simply for now, as is any other app's task with no day. Only a to-do
 * can be for whenever.
 */
const dueOf = (t: LifeTask, today: string) =>
  isTodo(t) || t.key.startsWith('milestone:') ? t.due : !t.due || (t.due < today && t.source !== 'pets') ? today : t.due

/** The pull distance that refreshes, as Budget's does. */
const PULL_TRIGGER = 70

/**
 * Current Tasks (plan 5.3): grouped by when they're due (late, today, this week, later, whenever) or by app, filtered
 * by who they're for. Your to-dos tick off right here; anything can be snoozed. Snoozed and done ones wait at the bottom.
 */
function QuestsHome({ onSignedOut }: { onSignedOut: () => void }) {
  const [tab, setTab] = useState<Tab>(() => (localStorage.getItem(TAB) === 'quests' ? 'quests' : 'tasks'))
  const [tasks, setTasks] = useState<LifeTask[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [groupBy, setGroupBy] = useState<GroupBy>(loadGroup)
  const [who, setWho] = useState<Who>(loadWho)
  const [snoozing, setSnoozing] = useState<LifeTask | null>(null)
  const [toast, setToast] = useState<{ text: string; undo?: () => void } | null>(null)
  const [busy, setBusy] = useState<string | null>(null)
  const [today, setToday] = useState(() => isoDay(new Date()))

  const fail = useCallback(
    (e: unknown) => {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(message(e))
    },
    [onSignedOut],
  )
  const load = useCallback(
    () =>
      lifeApi
        .tasks()
        .then((t) => {
          setTasks(t)
          setToday(isoDay(new Date()))
          setError(null)
        })
        .catch(fail),
    [fail],
  )
  useEffect(() => {
    void load()
  }, [load])
  useResume(load)

  // A toast goes on its own after a few seconds.
  useEffect(() => {
    if (!toast) return
    const t = setTimeout(() => setToast(null), 6000)
    return () => clearTimeout(t)
  }, [toast])

  // Pull to refresh (plan 5.3).
  const startY = useRef<number | null>(null)
  const [pull, setPull] = useState(0)
  const [refreshing, setRefreshing] = useState(false)
  async function refresh() {
    setRefreshing(true)
    await load()
    setRefreshing(false)
  }

  async function run(key: string, act: () => Promise<unknown>, done?: { text: string; undo?: () => Promise<unknown> }) {
    setBusy(key)
    try {
      await act()
      await load()
      if (done) setToast({ text: done.text, undo: done.undo && (() => void run(key, done.undo!)) })
    } catch (e) {
      fail(e)
    } finally {
      setBusy(null)
    }
  }

  function tick(t: LifeTask) {
    if (t.key.startsWith('milestone:')) {
      const id = keyId(t)
      return void run(t.key, () => questsApi.tickMilestone(id), { text: `Milestone reached: ${t.title}`, undo: () => questsApi.untickMilestone(id) })
    }
    if (t.key.startsWith('habit:')) {
      const id = keyId(t)
      return void run(t.key, () => questsApi.checkIn(id), { text: `Checked in: ${t.title}`, undo: () => questsApi.uncheckIn(id) })
    }
    const id = todoId(t)
    if (t.status === 'done') return void run(t.key, () => questsApi.undo(id))
    void run(
      t.key,
      async () => {
        const after = await questsApi.done(id)
        if (after.due && !after.done) setToast({ text: `Done. Next: ${shortDay(after.due)}`, undo: () => void run(t.key, () => questsApi.undo(id)) })
        else setToast({ text: `Done: ${t.title}`, undo: () => void run(t.key, () => questsApi.undo(id)) })
      },
    )
  }

  function pickTab(t: Tab) {
    setTab(t)
    localStorage.setItem(TAB, t)
  }
  function pickGroup(g: GroupBy) {
    setGroupBy(g)
    localStorage.setItem(GROUP, g)
  }
  function pickWho(w: Who) {
    setWho(w)
    localStorage.setItem(WHO, w)
  }

  const weekEnd = addDays(today, 6)
  const shown = (tasks ?? []).filter((t) => (who === 'mine' ? !t.assignedTo && !t.from : who === 'from' ? !!t.from : who === 'for' ? !!t.assignedTo : true))
  const open = shown.filter((t) => t.status === 'todo')
  const snoozed = shown.filter((t) => t.status === 'snoozed').sort((a, b) => (a.snoozedUntil ?? '').localeCompare(b.snoozedUntil ?? ''))
  const done = shown.filter((t) => t.status === 'done' && isTodo(t))
  const assigned = (tasks ?? []).some((t) => t.assignedTo || t.from)

  const groups =
    groupBy === 'when'
      ? [
          { key: 'late', label: 'Late', items: open.filter((t) => (dueOf(t, today) ?? today) < today) },
          { key: 'today', label: 'Today', items: open.filter((t) => dueOf(t, today) === today) },
          { key: 'week', label: 'This week', items: open.filter((t) => (dueOf(t, today) ?? '') > today && (dueOf(t, today) ?? '') <= weekEnd) },
          { key: 'later', label: 'Later', items: open.filter((t) => (dueOf(t, today) ?? '') > weekEnd) },
          { key: 'whenever', label: 'Whenever', items: open.filter((t) => !dueOf(t, today)) },
        ]
      : [
          ...apps.map((a) => ({ key: a.source, label: a.label, items: open.filter((t) => t.source === a.source) })),
          { key: 'other', label: 'Other', items: open.filter((t) => !apps.some((a) => a.source === t.source)) },
        ]

  const row = (t: LifeTask) => <TaskRow key={t.key} t={t} today={today} busy={busy === t.key} onTick={() => tick(t)} onSnooze={() => setSnoozing(t)} />

  return (
    <div
      onTouchStart={(e) => (startY.current = window.scrollY <= 0 && !refreshing ? e.touches[0].clientY : null)}
      onTouchMove={(e) => {
        if (startY.current === null) return
        const dy = e.touches[0].clientY - startY.current
        setPull(dy > 0 ? Math.min(dy * 0.6, 100) : 0)
      }}
      onTouchEnd={() => {
        if (pull >= PULL_TRIGGER) void refresh()
        setPull(0)
        startY.current = null
      }}
    >
      {(pull > 0 || refreshing) && (
        <div aria-live="polite" className="flex items-end justify-center overflow-hidden text-xs font-medium text-ink-soft" style={{ height: refreshing ? 32 : pull }}>
          <span className="pb-1">{refreshing ? 'Refreshing…' : pull >= PULL_TRIGGER ? 'Release to refresh' : 'Pull to refresh'}</span>
        </div>
      )}
      <Page className={toast ? 'pb-24!' : ''}>
        <PageHeader
          title="Quests"
          back={HOME_BACK}
          action={
            tab === 'tasks' ? (
              <a href="#/quests/todo/new" className={smallBtnOn}>
                Add a to-do
              </a>
            ) : undefined
          }
        />
        <Chips
          label="Show"
          value={tab}
          onChange={pickTab}
          options={[
            { value: 'tasks', label: 'Current Tasks' },
            { value: 'quests', label: 'Quests' },
          ]}
        />
        {tab === 'quests' ? (
          <QuestsList onSignedOut={onSignedOut} />
        ) : (
          <>
        <div className="mt-4">
        <span className={labelCls}>Group by</span>
        <Chips
          label="Group by"
          value={groupBy}
          onChange={pickGroup}
          options={[
            { value: 'when', label: 'When' },
            { value: 'app', label: 'App' },
          ]}
        />
        </div>
        {/* Who it's for (plan 5.3): shown once anything is assigned to you or by you. */}
        {(assigned || who !== 'all') && (
          <div className="mt-3">
            <span className={labelCls}>Whose</span>
            <Chips
              label="Whose tasks"
              value={who}
              onChange={pickWho}
              options={[
                { value: 'all', label: 'All' },
                { value: 'mine', label: 'Mine' },
                { value: 'from', label: 'From others' },
                { value: 'for', label: 'For others' },
              ]}
            />
          </div>
        )}

        {error && !tasks && <ErrorNotice message={error} onRetry={() => void load()} />}
        {!tasks && !error && <Loading shape="list" id="quests.tasks" />}
        {tasks && (
          <Remember id="quests.tasks">
            <h2 className="sr-only">Current tasks</h2>
            {error && <ErrorNotice message={error} />}
            {open.length === 0 && (
              <Card className="mt-6">
                <div className="flex items-center gap-3 px-5 py-4 text-sm">
                  <span className="w-7 shrink-0">{icons.tasks}</span>
                  <span>
                    <span className="block font-semibold">All caught up</span>
                    <span className="block text-xs text-ink-soft">{who === 'all' ? 'Nothing needs you right now' : 'Nothing here with this filter'}</span>
                  </span>
                </div>
              </Card>
            )}
            {groups
              .filter((g) => g.items.length > 0)
              .map((g) => (
                <section key={g.key} className="mt-6">
                  <h3 className={`mb-2 flex justify-between px-2 text-sm font-semibold ${g.key === 'late' ? 'text-danger' : 'text-ink-soft'}`}>
                    <span>{g.label}</span>
                    <span className="text-xs font-medium tabular-nums">{g.items.length}</span>
                  </h3>
                  <div className="rounded-3xl neu">
                    <ul className="divide-y divide-ink/[0.07]">{g.items.map(row)}</ul>
                  </div>
                </section>
              ))}
            <Sections
              open={0}
              sections={[
                { key: 'snoozed', label: 'Snoozed', items: snoozed },
                { key: 'done', label: 'Done this week', items: done },
              ].filter((s) => s.items.length > 0)}
            >
              {(items) => (
                <div className="rounded-3xl neu">
                  <ul className="divide-y divide-ink/[0.07]">{items.map(row)}</ul>
                </div>
              )}
            </Sections>
          </Remember>
        )}
          </>
        )}
      </Page>

      {snoozing && (
        <SnoozeSheet
          t={snoozing}
          today={today}
          onClose={() => setSnoozing(null)}
          onPick={(until) => {
            const t = snoozing
            setSnoozing(null)
            void run(t.key, () => questsApi.snooze(snoozeKey(t), until), {
              text: until ? `Snoozed until ${shortDay(until)}` : `${t.title} is back`,
              undo: until ? () => questsApi.snooze(snoozeKey(t), t.snoozedUntil ?? null) : undefined,
            })
          }}
        />
      )}

      {/* Not over the snooze sheet. */}
      {toast &&
        !snoozing &&
        createPortal(
          <div role="status" className="fixed inset-x-0 bottom-[max(1rem,env(safe-area-inset-bottom))] z-40 flex justify-center px-4">
            <div className="flex max-w-md items-center gap-4 rounded-2xl bg-ink px-4 py-3 text-sm text-surface shadow-lg">
              <span className="min-w-0 truncate">{toast.text}</span>
              {toast.undo && (
                <button
                  type="button"
                  className="shrink-0 font-semibold text-gold"
                  onClick={() => {
                    toast.undo!()
                    setToast(null)
                  }}
                >
                  Undo
                </button>
              )}
            </div>
          </div>,
          document.body,
        )}
    </div>
  )
}

/** When a task's due, for its row: "Today", "Tue, Dec 8", or late. Other apps' tasks say it in their own words. */
function dueText(t: LifeTask, today: string) {
  if (t.status === 'snoozed' && t.snoozedUntil) return `Back ${dayLabel(t.snoozedUntil, today).replace(/^Tomorrow$/, 'tomorrow')}`
  if (!t.due || !isTodo(t)) return null
  if (t.due < today) {
    const n = (Date.parse(today) - Date.parse(t.due)) / 86_400_000
    return n === 1 ? 'Due yesterday' : `${n} days late`
  }
  return dayLabel(t.due, today)
}

/**
 * One task: a to-do has a round box to tick it off (or, done, to take it back); anything else shows its app's icon and
 * opens where it's done. The bell at the end snoozes it, or wakes a snoozed one.
 */
function TaskRow({ t, today, busy, onTick, onSnooze }: { t: LifeTask; today: string; busy: boolean; onTick: () => void; onSnooze: () => void }) {
  const late = t.status === 'todo' && isTodo(t) && !!t.due && t.due < today
  const parts = [dueText(t, today), t.from ? `From ${t.from}` : null, t.assignedTo ? `${t.assignedTo}’s to do` : null, t.detail].filter(Boolean)
  const done = t.status === 'done'
  return (
    <li className="flex items-center gap-3 px-5 py-3 text-sm">
      {tickable(t) ? (
        <button
          type="button"
          onClick={onTick}
          disabled={busy || t.status === 'snoozed'}
          aria-label={done ? `Not done: ${t.title}` : t.key.startsWith('habit:') ? `Check in: ${t.title}` : `Done: ${t.title}`}
          className={`grid size-7 shrink-0 place-items-center rounded-full border-2 ${done ? 'border-primary bg-primary text-primary-ink' : 'border-ink-faint'} disabled:opacity-50`}
        >
          {done && (
            <svg viewBox="0 0 20 20" className="size-4" fill="none" stroke="currentColor" strokeWidth="2.6" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
              <path d="m5 10.5 3.2 3.2L15 6.5" />
            </svg>
          )}
        </button>
      ) : (
        <span className="w-7 shrink-0">{taskIcon(t)}</span>
      )}
      <a href={t.link} className="min-w-0 flex-1">
        <span className={`block font-semibold ${done ? 'text-ink-soft line-through' : ''}`}>{t.title}</span>
        {parts.length > 0 && (
          <span className="mt-0.5 block truncate text-xs text-ink-soft">
            {late ? (
              <>
                <span className="font-semibold text-danger">{parts[0]}</span>
                {parts.length > 1 && ` · ${parts.slice(1).join(' · ')}`}
              </>
            ) : (
              parts.join(' · ')
            )}
          </span>
        )}
        {/* Tasks that tick themselves off show how far along they are (plan 5.3). */}
        {t.progress && t.progress.total > 0 && (
          <span className="mt-1.5 block h-1.5 overflow-hidden rounded-full bg-ink/[0.08]" role="progressbar" aria-valuemin={0} aria-valuemax={t.progress.total} aria-valuenow={t.progress.done} aria-label={`${t.progress.done} of ${t.progress.total} done`}>
            <span className="block h-full rounded-full bg-primary" style={{ width: `${(100 * t.progress.done) / t.progress.total}%` }} />
          </span>
        )}
      </a>
      {!done && (
        <button
          type="button"
          onClick={onSnooze}
          disabled={busy}
          aria-label={t.status === 'snoozed' ? `Wake ${t.title}` : `Snooze ${t.title}`}
          title={t.status === 'snoozed' ? 'Wake' : 'Snooze'}
          className="grid size-9 shrink-0 place-items-center rounded-full text-ink-soft disabled:opacity-50"
        >
          <svg viewBox="0 0 20 20" className="size-5" fill="none" stroke="currentColor" strokeWidth="1.6" strokeLinecap="round" strokeLinejoin="round" aria-hidden>
            <circle cx="10" cy="11" r="6" />
            <path d="M10 8v3.2l2 1.3M4 4.5 6 3M16 4.5 14 3" />
          </svg>
        </button>
      )}
    </li>
  )
}

/** Put a task off: tomorrow, in a few days, a week, or a day you pick (up to 90 days). A snoozed one can come back now. */
function SnoozeSheet({ t, today, onClose, onPick }: { t: LifeTask; today: string; onClose: () => void; onPick: (until: string | null) => void }) {
  const [day, setDay] = useState('')
  const close = useRef<HTMLButtonElement>(null)
  useEffect(() => {
    close.current?.focus()
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && onClose()
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [onClose])
  const options = [
    { label: 'Tomorrow', until: addDays(today, 1) },
    { label: 'In 3 days', until: addDays(today, 3) },
    { label: 'Next week', until: addDays(today, 7) },
  ]
  return createPortal(
    <div className="fixed inset-0 z-30 flex items-end justify-center bg-slate-900/40" onClick={onClose}>
      <div role="dialog" aria-modal="true" aria-labelledby="snooze-h" onClick={(e) => e.stopPropagation()} className={sheetCls}>
        <div className="flex items-center justify-between gap-3">
          <h2 id="snooze-h" className="min-w-0 truncate text-lg font-semibold">
            {t.status === 'snoozed' ? 'Snoozed' : 'Snooze'}: {t.title}
          </h2>
          <button ref={close} type="button" onClick={onClose} className="rounded-full bg-ink/[0.07] px-3 py-1.5 text-xs font-semibold">
            Close
          </button>
        </div>
        <p className="mt-1 text-xs text-ink-soft">It leaves Home and your app’s tasks until then, for you only. Nothing else changes.</p>
        {t.status === 'snoozed' && (
          <div className="mt-4">
            <Button onClick={() => onPick(null)}>Bring it back now</Button>
          </div>
        )}
        <div className="mt-4 flex flex-wrap gap-2">
          {options.map((o) => (
            <button key={o.label} type="button" className={smallBtn} onClick={() => onPick(o.until)}>
              {o.label} <span className="font-normal text-ink-soft">{shortDay(o.until)}</span>
            </button>
          ))}
        </div>
        <div className="mt-4 flex items-center gap-2">
          <DateField label="Snooze until" placeholder="Pick a day" value={day} min={addDays(today, 1)} max={addDays(today, 90)} onChange={setDay} />
          <button type="button" className={smallBtnOn} disabled={!day} onClick={() => onPick(day)}>
            Snooze
          </button>
        </div>
      </div>
    </div>,
    document.body,
  )
}

// ---- A to-do ----

const repeats: { value: TodoRepeat; label: string }[] = [
  { value: 'none', label: 'Once' },
  { value: 'daily', label: 'Daily' },
  { value: 'weekly', label: 'Weekly' },
  { value: 'biweekly', label: 'Every 2 weeks' },
  { value: 'monthly', label: 'Monthly' },
  { value: 'yearly', label: 'Yearly' },
]

type Form = { title: string; notes: string; due: string; repeat: TodoRepeat; done: boolean }

/** Add or change a to-do (plan 4.3): a name, a day it's due if it has one, a repeat from that day, and notes. */
function TodoScreen({ id, onSignedOut }: { id: string; onSignedOut: () => void }) {
  const isNew = id === 'new'
  const [form, setForm] = useState<Form | null>(isNew ? { title: '', notes: '', due: '', repeat: 'none', done: false } : null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [gone, setGone] = useState(false)
  const set = (p: Partial<Form>) => setForm((f) => (f ? { ...f, ...p } : f))

  useEffect(() => {
    if (isNew) return
    questsApi
      .todo(id)
      .then((t) => setForm({ title: t.title, notes: t.notes ?? '', due: t.due ?? '', repeat: t.repeat, done: t.done }))
      .catch((e: unknown) => {
        if (e instanceof ApiError && e.status === 401) return onSignedOut()
        if (e instanceof ApiError && e.status === 404) return setGone(true)
        setError(message(e))
      })
  }, [id, isNew, onSignedOut])

  async function act(f: () => Promise<unknown>) {
    setBusy(true)
    try {
      await f()
      window.location.hash = '#/quests'
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(message(e))
      setBusy(false)
    }
  }

  function save(ev: FormEvent) {
    ev.preventDefault()
    if (!form) return
    const input = { title: form.title, notes: form.notes || null, due: form.due || null, repeat: form.due ? form.repeat : 'none' }
    void act(() => (isNew ? questsApi.add(input) : questsApi.update(id, input)))
  }

  async function remove() {
    if (!form) return
    if (!(await ask(`Delete ${form.title}?`, { yes: 'Delete', danger: true }))) return
    void act(() => questsApi.remove(id))
  }

  if (gone)
    return (
      <Page>
        <PageHeader title="To-do" back={QUESTS_BACK} />
        <p className="mt-6 text-sm text-ink-soft">That to-do isn’t here anymore.</p>
      </Page>
    )

  return (
    <Page>
      <PageHeader title={isNew ? 'Add a to-do' : form?.title || 'To-do'} back={QUESTS_BACK} />
      {error && <ErrorNotice message={error} />}
      {!form && !error && <Loading shape="list" />}
      {form && (
        <form onSubmit={save}>
          <Card>
            <div className="p-5">
              <Field label="Name">
                <input className={fieldCls} value={form.title} maxLength={80} onChange={(e) => set({ title: e.target.value })} placeholder="Renew passport" required />
              </Field>
              <div className="mt-4">
                <span className={labelCls}>Due</span>
                <div className="mt-1 flex items-center gap-2">
                  <DateField label="Due" placeholder="Whenever" value={form.due} onChange={(v) => set({ due: v })} />
                  {form.due && (
                    <button type="button" className={smallBtn} onClick={() => set({ due: '', repeat: 'none' })}>
                      No day
                    </button>
                  )}
                </div>
              </div>
              {form.due && (
                <div className="mt-4">
                  <span className={labelCls}>Repeats</span>
                  <Chips label="Repeats" value={form.repeat} onChange={(v) => set({ repeat: v })} options={repeats} />
                  {form.repeat !== 'none' && <p className="mt-2 text-xs text-ink-soft">Tick it off and it moves to the next one. It shows on Days.</p>}
                </div>
              )}
              <Field label="Notes">
                <textarea className={`${fieldCls} min-h-24`} value={form.notes} maxLength={500} onChange={(e) => set({ notes: e.target.value })} />
              </Field>
            </div>
          </Card>
          <div className="mt-6 space-y-3">
            <Button type="submit" disabled={busy}>
              {isNew ? 'Add' : 'Save'}
            </Button>
            {!isNew && (
              <Button kind="secondary" onClick={() => void act(() => (form.done ? questsApi.undo(id) : questsApi.done(id)))} disabled={busy}>
                {form.done ? 'Not done yet' : 'Mark done'}
              </Button>
            )}
            {!isNew && (
              <Button kind="secondary" onClick={() => void remove()} disabled={busy}>
                <span className="text-danger">Delete</span>
              </Button>
            )}
          </div>
        </form>
      )}
    </Page>
  )
}
