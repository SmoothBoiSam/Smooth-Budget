import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { ApiError, daysApi, lifeApi, type EventInput, type EventRepeat, type FeedLink, type FeedStatus, type TimelineItem } from './api'
import { ask } from './confirm'
import { addDays, dateOf, DAYS_BACK, type CalendarView, dayLabel, dotOf, groupOf, groups, isoDay, lastDay, loadHidden, saveHidden, whenText, type Group } from './days'
import { HOME_BACK } from './nav'
import { useResume } from './offline'
import { Calendar, FlightList } from './DaysViews'
import { fieldCls, labelCls } from './pets'
import { Chips, Field } from './PetsParts'
import { Button, Card, DateField, ErrorNotice, GearLink, Loading, Remember, Page, PageHeader, smallBtn, smallBtnOn } from './ui'

/** A time box beside a day: as tall as the day's, a fixed width so the day keeps the rest of the row. */
const timeCls = 'block min-h-11 w-32 shrink-0 rounded-xl neu-inset px-3 py-2 text-base'

/** How many days the agenda loads at a time. */
const CHUNK = 28

const message = (e: unknown) => (e instanceof Error ? e.message : 'Something went wrong.')

/**
 * Smooth Days (Smooth Life plan 5.2, DECISIONS.md 370, 374): the shared timeline as an agenda, a day, a week or a month,
 * with your own events. Everything else on it comes from the other apps, worked out fresh each time.
 */
export default function DaysApp({ onSignedOut }: { onSignedOut: () => void }) {
  // The app's route stays 'days' from page to page, so this follows the address itself.
  const [hash, setHash] = useState(window.location.hash)
  useEffect(() => {
    const onHash = () => setHash(window.location.hash)
    window.addEventListener('hashchange', onHash)
    return () => window.removeEventListener('hashchange', onHash)
  }, [])
  const [path, query] = hash.replace(/^#\/days\/?/, '').split('?')
  const [page, id] = path.split('/')
  if (page === 'settings') return <DaysSettings onSignedOut={onSignedOut} />
  if (page === 'event' && id) return <EventScreen key={id} id={id} day={new URLSearchParams(query).get('day')} onSignedOut={onSignedOut} />
  return <DaysHome onSignedOut={onSignedOut} />
}

// ---- Days' home ----

type View = 'agenda' | CalendarView
const views: { value: View; label: string }[] = [
  { value: 'agenda', label: 'Agenda' },
  { value: 'day', label: 'Day' },
  { value: 'week', label: 'Week' },
  { value: 'month', label: 'Month' },
]
// The view is kept on this device, like the filters.
const VIEW = 'days.view'
const loadView = (): View => views.find((v) => v.value === localStorage.getItem(VIEW))?.value ?? 'agenda'

/** The views (DECISIONS.md 374): the agenda (the default), a day or a week to scale, or a month. Filters apply to all. */
function DaysHome({ onSignedOut }: { onSignedOut: () => void }) {
  const [view, setView] = useState<View>(loadView)
  const [focus, setFocus] = useState(() => isoDay(new Date()))
  const [hidden, setHidden] = useState<Group[]>(loadHidden)

  function pick(v: View) {
    setView(v)
    localStorage.setItem(VIEW, v)
  }
  function toggle(g: Group) {
    const next = hidden.includes(g) ? hidden.filter((x) => x !== g) : [...hidden, g]
    setHidden(next)
    saveHidden(next)
  }
  const addHref = view === 'agenda' ? '#/days/event/new' : `#/days/event/new?day=${focus}`

  return (
    <Page>
      <PageHeader
        title="Days"
        back={HOME_BACK}
        action={
          <span className="flex items-center gap-3">
            <a href={addHref} className={smallBtnOn}>
              Add
            </a>
            <GearLink href="#/days/settings" label="Days settings" />
          </span>
        }
      />
      <Chips label="View" value={view} onChange={pick} options={views} />
      {/* Filters (plan 5.2): show or hide each app's things. Kept on this device. */}
      <div role="group" aria-label="Show on Days" className="mt-3 flex flex-wrap gap-2">
        {groups.map((g) => {
          const on = !hidden.includes(g.key)
          return (
            <button key={g.key} type="button" aria-pressed={on} onClick={() => toggle(g.key)} className={`${smallBtn} ${on ? '' : 'opacity-60'}`}>
              <span aria-hidden className={`size-2 rounded-full ${on ? g.dot : 'bg-ink-faint'}`} />
              <span className={on ? '' : 'line-through'}>{g.label}</span>
            </button>
          )
        })}
      </div>
      {view === 'agenda' ? (
        <Agenda hidden={hidden} onSignedOut={onSignedOut} />
      ) : (
        <Calendar
          view={view}
          focus={focus}
          onFocus={setFocus}
          onOpenDay={(d) => {
            setFocus(d)
            pick('day')
          }}
          hidden={hidden}
          onSignedOut={onSignedOut}
        />
      )}
    </Page>
  )
}

// ---- The agenda ----

function Agenda({ hidden, onSignedOut }: { hidden: Group[]; onSignedOut: () => void }) {
  const [items, setItems] = useState<TimelineItem[] | null>(null)
  const [today, setToday] = useState(() => isoDay(new Date()))
  const [until, setUntil] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const fail = useCallback(
    (e: unknown) => {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(message(e))
    },
    [onSignedOut],
  )
  const load = useCallback(() => {
    const from = isoDay(new Date())
    const to = addDays(from, CHUNK - 1)
    lifeApi
      .timeline(from, to)
      .then((t) => {
        setItems(t.items)
        setToday(t.today)
        setUntil(t.to)
        setError(null)
      })
      .catch(fail)
  }, [fail])
  useEffect(load, [load])
  useResume(load)

  async function more() {
    if (!until || !items) return
    setBusy(true)
    try {
      const t = await lifeApi.timeline(addDays(until, 1), addDays(until, CHUNK))
      // Something that spans the two ranges comes back in both.
      const seen = new Set(items.map((i) => `${i.source}:${i.sourceId}`))
      setItems([...items, ...t.items.filter((i) => !seen.has(`${i.source}:${i.sourceId}`))])
      setUntil(t.to)
    } catch (e) {
      fail(e)
    } finally {
      setBusy(false)
    }
  }

  // Each item on every day it covers, from today on: a trip shows on each of its days.
  const byDay = new Map<string, TimelineItem[]>()
  if (items && until)
    for (const i of items.filter((x) => !hidden.includes(groupOf(x)))) {
      const last = lastDay(i)
      for (let d = dateOf(i.start) < today ? today : dateOf(i.start); d <= last && d <= until; d = addDays(d, 1)) byDay.set(d, [...(byDay.get(d) ?? []), i])
    }
  if (items) byDay.set(today, byDay.get(today) ?? [])
  const days = [...byDay.keys()].sort()
  // All-day things first, then by time; a trip's middle days count as all day.
  const order = (i: TimelineItem, d: string) => (i.allDay || (dateOf(i.start) < d && lastDay(i) > d) ? '' : dateOf(i.start) < d ? '00:00' : i.start.slice(11, 16))

  return (
    <>
      {error && <ErrorNotice message={error} onRetry={items ? undefined : load} />}
      {!items && !error && <Loading shape="list" id="days.agenda" />}
      {items && (
        <Remember id="days.agenda">
          {days.map((d) => (
            <Card
              key={d}
              title={dayLabel(d, today)}
              action={
                <a href={`#/days/event/new?day=${d}`} className="text-xs font-semibold text-accent" aria-label={`Add an event on ${dayLabel(d, today)}`}>
                  Add
                </a>
              }
            >
              {(byDay.get(d) ?? []).length === 0 ? (
                <p className="px-5 py-4 text-sm text-ink-soft">Nothing on {d === today ? 'today' : 'this day'}</p>
              ) : (
                <ul className="divide-y divide-ink/[0.07]">
                  {byDay
                    .get(d)!
                    .slice()
                    .sort((a, b) => order(a, d).localeCompare(order(b, d)) || a.title.localeCompare(b.title))
                    .map((i) => (
                      <li key={`${i.source}:${i.sourceId}`}>
                        <a href={i.link} className="flex items-start gap-3 px-5 py-3.5 text-sm">
                          <span className="w-[5.5rem] shrink-0 pt-px text-xs font-semibold tabular-nums text-ink-soft">{whenText(i, d)}</span>
                          <span aria-hidden className={`mt-1.5 size-2 shrink-0 rounded-full ${dotOf(i)}`} />
                          <span className="min-w-0 flex-1">
                            <span className="block font-semibold">{i.title}</span>
                            <span className="block truncate text-xs text-ink-soft">
                              {[groups.find((g) => g.key === groupOf(i))!.label.replace(/s$/, ''), i.sharedBy && i.kind !== 'trip' ? `${i.sharedBy}’s` : null, i.detail]
                                .filter(Boolean)
                                .join(' · ')}
                            </span>
                            {/* A trip's flights that day, stacked in order (plan 5.2). */}
                            <FlightList i={i} day={d} />
                          </span>
                        </a>
                      </li>
                    ))}
                </ul>
              )}
            </Card>
          ))}
        </Remember>
      )}
      {items && until && (
        <div className="mt-6">
          <Button kind="secondary" onClick={() => void more()} disabled={busy}>
            Show the {CHUNK} days after {dayLabel(until, today)}
          </Button>
        </div>
      )}
    </>
  )
}

// ---- An event ----

const repeats: { value: EventRepeat; label: string }[] = [
  { value: 'none', label: 'Never' },
  { value: 'daily', label: 'Daily' },
  { value: 'weekly', label: 'Weekly' },
  { value: 'biweekly', label: 'Every 2 weeks' },
  { value: 'monthly', label: 'Monthly' },
  { value: 'yearly', label: 'Yearly' },
]

type Form = {
  title: string
  allDay: boolean
  startDay: string
  startTime: string
  endDay: string
  endTime: string
  place: string
  notes: string
  repeat: EventRepeat
  until: string
  away: boolean
  private: boolean
}

function blank(day: string): Form {
  return { title: '', allDay: false, startDay: day, startTime: '09:00', endDay: day, endTime: '10:00', place: '', notes: '', repeat: 'none', until: '', away: false, private: false }
}

/** An event's page: add one, or see and change yours. A change is to every repeat of it (DECISIONS.md 371). */
function EventScreen({ id, day, onSignedOut }: { id: string; day: string | null; onSignedOut: () => void }) {
  const isNew = id === 'new'
  const [form, setForm] = useState<Form | null>(() => (isNew ? blank(day && /^\d{4}-\d{2}-\d{2}$/.test(day) ? day : isoDay(new Date())) : null))
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [gone, setGone] = useState(false)

  useEffect(() => {
    if (isNew) return
    daysApi
      .event(id)
      .then((e) =>
        setForm({
          title: e.title,
          allDay: e.allDay,
          startDay: dateOf(e.start),
          startTime: e.start.slice(11, 16),
          endDay: dateOf(e.end),
          endTime: e.end.slice(11, 16),
          place: e.place ?? '',
          notes: e.notes ?? '',
          repeat: e.repeat,
          until: e.repeatUntil ?? '',
          away: e.away,
          private: e.private,
        }),
      )
      .catch((e: unknown) => {
        if (e instanceof ApiError && e.status === 401) return onSignedOut()
        if (e instanceof ApiError && e.status === 404) return setGone(true)
        setError(message(e))
      })
  }, [id, isNew, onSignedOut])

  const set = (change: Partial<Form>) => setForm((f) => (f ? { ...f, ...change } : f))

  async function save(ev: FormEvent) {
    ev.preventDefault()
    if (!form) return
    const input: EventInput = {
      title: form.title,
      start: `${form.startDay}T${form.allDay ? '00:00' : form.startTime}:00`,
      end: `${form.endDay}T${form.allDay ? '00:00' : form.endTime}:00`,
      allDay: form.allDay,
      place: form.place || null,
      notes: form.notes || null,
      repeat: form.repeat,
      repeatUntil: form.repeat !== 'none' && form.until ? form.until : null,
      away: form.away,
      private: form.private,
    }
    setBusy(true)
    try {
      if (isNew) await daysApi.add(input)
      else await daysApi.update(id, input)
      window.location.hash = '#/days'
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(message(e))
    } finally {
      setBusy(false)
    }
  }

  async function remove() {
    if (!form) return
    const many = form.repeat !== 'none' ? ' and every repeat of it' : ''
    if (!(await ask(`Delete ${form.title}${many}?`, { yes: 'Delete', danger: true }))) return
    setBusy(true)
    try {
      await daysApi.remove(id)
      window.location.hash = '#/days'
    } catch (e) {
      setError(message(e))
      setBusy(false)
    }
  }

  if (gone)
    return (
      <Page>
        <PageHeader title="Event" back={DAYS_BACK} />
        <p className="mt-6 text-sm text-ink-soft">That event isn’t here anymore.</p>
      </Page>
    )

  return (
    <Page>
      <PageHeader title={isNew ? 'Add an event' : form?.title || 'Event'} back={DAYS_BACK} />
      {error && <ErrorNotice message={error} />}
      {!form && !error && <Loading shape="list" />}
      {form && (
        <form onSubmit={(e) => void save(e)}>
          <Card>
            <div className="p-5">
              <Field label="Name">
                <input className={fieldCls} value={form.title} maxLength={80} onChange={(e) => set({ title: e.target.value })} required />
              </Field>
              <div className="mt-4">
                <span className={labelCls}>When</span>
                <Chips
                  label="All day or at a time"
                  value={form.allDay ? 'day' : 'time'}
                  onChange={(v) => set({ allDay: v === 'day' })}
                  options={[
                    { value: 'time', label: 'At a time' },
                    { value: 'day', label: 'All day' },
                  ]}
                />
              </div>
              <div className="mt-4">
                <span className={labelCls}>{form.allDay ? 'First day' : 'Starts'}</span>
                <div className="mt-1 flex gap-2">
                  <DateField label="Start day" placeholder="Pick a day" value={form.startDay} onChange={(v) => v && set({ startDay: v, endDay: form.endDay < v ? v : form.endDay })} />
                  {!form.allDay && (
                    <input type="time" aria-label="Start time" className={timeCls} value={form.startTime} onChange={(e) => set({ startTime: e.target.value })} required />
                  )}
                </div>
              </div>
              <div className="mt-4">
                <span className={labelCls}>{form.allDay ? 'Last day' : 'Ends'}</span>
                <div className="mt-1 flex gap-2">
                  <DateField label="End day" placeholder="Pick a day" value={form.endDay} min={form.startDay} onChange={(v) => v && set({ endDay: v })} />
                  {!form.allDay && (
                    <input type="time" aria-label="End time" className={timeCls} value={form.endTime} onChange={(e) => set({ endTime: e.target.value })} required />
                  )}
                </div>
              </div>
              <div className="mt-4">
                <span className={labelCls}>Repeats</span>
                <Chips label="Repeats" value={form.repeat} onChange={(v) => set({ repeat: v })} options={repeats} />
              </div>
              {form.repeat !== 'none' && (
                <div className="mt-4">
                  <span className={labelCls}>Until</span>
                  <div className="mt-1 flex items-center gap-2">
                    <DateField label="Repeat until" placeholder="No end" value={form.until} min={form.startDay} onChange={(v) => set({ until: v })} />
                    {form.until && (
                      <button type="button" className={smallBtn} onClick={() => set({ until: '' })}>
                        No end
                      </button>
                    )}
                  </div>
                </div>
              )}
              <Field label="Place">
                <input className={fieldCls} value={form.place} maxLength={120} onChange={(e) => set({ place: e.target.value })} />
              </Field>
              {!isNew && form.place.trim() && (
                <a href={`https://maps.apple.com/?q=${encodeURIComponent(form.place.trim())}`} target="_blank" rel="noreferrer" className="mt-2 inline-block text-xs font-semibold text-accent">
                  Directions
                </a>
              )}
              <Field label="Notes">
                <textarea className={`${fieldCls} min-h-24`} value={form.notes} maxLength={1000} onChange={(e) => set({ notes: e.target.value })} />
              </Field>
              <label className="mt-5 flex items-start gap-3 text-sm">
                <input type="checkbox" checked={form.away} onChange={(e) => set({ away: e.target.checked })} className="mt-0.5 size-5 shrink-0 accent-accent" />
                <span>
                  <span className="block font-semibold">I’m away</span>
                  <span className="block text-xs text-ink-soft">Pets plans care around it, like a trip.</span>
                </span>
              </label>
              <label className="mt-4 flex items-start gap-3 text-sm">
                <input type="checkbox" checked={form.private} onChange={(e) => set({ private: e.target.checked })} className="mt-0.5 size-5 shrink-0 accent-accent" />
                <span>
                  <span className="block font-semibold">Private</span>
                  <span className="block text-xs text-ink-soft">Never shared, even with people who see your calendar.</span>
                </span>
              </label>
            </div>
          </Card>
          <div className="mt-6 space-y-3">
            <Button type="submit" disabled={busy}>
              {isNew ? 'Add' : 'Save'}
            </Button>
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

// ---- Settings: the calendar feed ----

const when = (utc: string) => new Date(utc).toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' })

/**
 * Subscribe in your phone's calendar (plan 5.2, DECISIONS.md 376): a private link Apple or Google Calendar reads, shown
 * once when it's made. A new one stops the old one.
 */
function DaysSettings({ onSignedOut }: { onSignedOut: () => void }) {
  const [status, setStatus] = useState<FeedStatus | null>(null)
  const [link, setLink] = useState<FeedLink | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [copied, setCopied] = useState(false)

  const fail = useCallback(
    (e: unknown) => {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(message(e))
    },
    [onSignedOut],
  )
  const load = useCallback(() => {
    daysApi.feed().then(setStatus).catch(fail)
  }, [fail])
  useEffect(load, [load])

  async function make() {
    if (status?.on && !(await ask('Make a new link? The one your calendar uses now stops working, so you’ll add the new one there.', { yes: 'New link' }))) return
    setBusy(true)
    try {
      const l = await daysApi.newFeed()
      setLink(l)
      setCopied(false)
      setStatus({ on: true, createdUtc: l.createdUtc, lastReadUtc: null })
      setError(null)
    } catch (e) {
      fail(e)
    } finally {
      setBusy(false)
    }
  }

  async function off() {
    if (!(await ask('Turn off the calendar feed? Smooth Life’s dates leave your phone’s calendar the next time it checks.', { yes: 'Turn off', danger: true }))) return
    setBusy(true)
    try {
      await daysApi.feedOff()
      setLink(null)
      setStatus({ on: false, createdUtc: null, lastReadUtc: null })
    } catch (e) {
      fail(e)
    } finally {
      setBusy(false)
    }
  }

  async function copy() {
    if (!link) return
    try {
      await navigator.clipboard.writeText(link.url)
      setCopied(true)
    } catch {
      setError('Couldn’t copy. Press and hold the link to copy it.')
    }
  }

  const webcal = link?.url.replace(/^https?:/, 'webcal:')
  return (
    <Page>
      <PageHeader title="Days settings" back={DAYS_BACK} />
      {error && <ErrorNotice message={error} />}
      {!status && !error && <Loading shape="list" />}
      {status && (
        <Card title="Subscribe in your calendar">
          <div className="p-5 text-sm">
            <p className="text-ink-soft">
              Your trips with their flights, your events, paydays, bills, card due dates and pet care, from a month back to six months ahead, in Apple or Google Calendar. It
              updates on its own. What others share with you stays here.
            </p>
            {link ? (
              <>
                <p className="mt-4 font-semibold">Your private link</p>
                <p className="mt-1 break-all rounded-xl neu-inset px-3 py-2.5 font-mono text-xs select-all">{link.url}</p>
                <p className="mt-2 text-xs text-gold-ink">It’s shown only now. Anyone with it can see these dates, so keep it to your calendar.</p>
                <div className="mt-4 flex flex-wrap gap-2">
                  <button type="button" className={smallBtnOn} onClick={() => void copy()}>
                    {copied ? 'Copied' : 'Copy link'}
                  </button>
                  <a href={webcal} className={smallBtn}>
                    Add to Apple Calendar
                  </a>
                  <a href={`https://calendar.google.com/calendar/r?cid=${encodeURIComponent(webcal!)}`} target="_blank" rel="noreferrer" className={smallBtn}>
                    Add to Google Calendar
                  </a>
                </div>
              </>
            ) : status.on ? (
              <p className="mt-4">
                On since {when(status.createdUtc!)}
                {status.lastReadUtc ? `; your calendar last checked ${when(status.lastReadUtc)}` : '; your calendar hasn’t checked yet'}. The link was shown when it was made. Need it
                again? Make a new one.
              </p>
            ) : null}
            <div className="mt-5 space-y-3">
              <Button kind={link ? 'secondary' : 'primary'} onClick={() => void make()} disabled={busy}>
                {status.on ? 'Make a new link' : 'Make my link'}
              </Button>
              {status.on && (
                <Button kind="secondary" onClick={() => void off()} disabled={busy}>
                  <span className="text-danger">Turn off</span>
                </Button>
              )}
            </div>
          </div>
        </Card>
      )}
    </Page>
  )
}
