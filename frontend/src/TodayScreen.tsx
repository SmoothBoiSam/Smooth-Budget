import { useCallback, useEffect, useState, type ReactNode } from 'react'
import { ApiError, api, lifeApi, type HomeSummary, type LifeTask, type Me, type TimelineItem } from './api'
import { formatCents } from './format'
import { icons } from './icons'
import { saved, useOnline, useResume } from './offline'
import { Card, ErrorNotice, Loading, Notice, Page, PageHeader, Row, Rows } from './ui'

/** "2026-12-03" for a local date. */
function isoDay(d: Date): string {
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
}
function addDays(iso: string, n: number): string {
  const [y, m, d] = iso.split('-').map(Number)
  return isoDay(new Date(y, m - 1, d + n))
}
/** "05:45" from "2026-12-03T05:45:00" -> "5:45 AM". */
function clock(local: string): string {
  const [h, m] = local.slice(11, 16).split(':').map(Number)
  return new Date(2000, 0, 1, h, m).toLocaleTimeString('en-US', { hour: 'numeric', minute: '2-digit' })
}
function longDay(iso: string): string {
  const [y, m, d] = iso.split('-').map(Number)
  return new Date(y, m - 1, d).toLocaleDateString('en-US', { weekday: 'long', month: 'long', day: 'numeric' })
}

const kindIcon: Record<string, ReactNode> = { trip: icons.plane, payday: icons.payday, bill: icons.bills, card: icons.debt }
const taskIcon = (t: LifeTask) => (t.source === 'people' ? icons.people : t.key === 'review' ? icons.transactions : t.key.startsWith('paytasks') ? icons.payTasks : t.key.startsWith('upload') ? icons.upload : icons.tasks)

/**
 * When a timed item happens on a day: its start ("5:45 AM"), its end if it began on an earlier day ("Until 4:10 PM"), or
 * "All day" for a day in the middle of a trip.
 */
function when(item: TimelineItem, day: string): string | undefined {
  if (item.allDay) return undefined
  const startDay = item.start.slice(0, 10)
  const endDay = item.end?.slice(0, 10) ?? startDay
  if (startDay === day) return clock(item.start)
  if (endDay === day && item.end) return `Until ${clock(item.end)}`
  return 'All day'
}

function DayCard({ title, day, items }: { title: string; day: string; items: TimelineItem[] }) {
  const onDay = items.filter((i) => i.start.slice(0, 10) <= day && (i.end ?? i.start).slice(0, 10) >= day)
  return (
    <Card title={title}>
      <Rows>
        {onDay.length === 0 ? (
          <Row label={<span className="text-ink-soft">Nothing planned</span>} />
        ) : (
          onDay.map((i) => (
            <Row key={i.sourceId} icon={i.sharedBy ? icons.people : (kindIcon[i.kind] ?? icons.tab)} label={<span className="font-semibold">{i.title}</span>} hint={i.detail ?? undefined} value={when(i, day)} href={i.link} />
          ))
        )}
      </Rows>
    </Card>
  )
}

/**
 * Today (Smooth Life plan 3, DECISIONS.md 334): the app's front door. Today's and tomorrow's timeline, what's waiting on
 * you from every sub app, and the sub apps themselves at the bottom, each with something live from it. Budget is the
 * only sub app so far; the others join the Apps list as they're built.
 */
export default function TodayScreen({ me, onSignedOut }: { me: Me; onSignedOut: () => void }) {
  const [items, setItems] = useState<TimelineItem[] | null>(null)
  const [today, setToday] = useState(() => isoDay(new Date()))
  const [tasks, setTasks] = useState<LifeTask[] | null>(null)
  const [home, setHome] = useState<HomeSummary | null>(() => saved.home(me.householdId)?.summary ?? null)
  const [error, setError] = useState<string | null>(null)
  const [again, setAgain] = useState(0)
  const online = useOnline()
  useResume(useCallback(() => setAgain((n) => n + 1), []))

  useEffect(() => {
    const failed = (e: unknown) => {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(e instanceof Error ? e.message : 'Something went wrong.')
    }
    // Without dates the server starts from the household's own today, so a phone in another time zone still sees home's.
    lifeApi
      .timeline()
      .then((t) => {
        setError(null)
        setToday(t.today)
        setItems(t.items)
      })
      .catch(failed)
    lifeApi.tasks().then(setTasks).catch(failed)
    api
      .homeSummary()
      .then((h) => {
        saved.setHome(me.householdId, h)
        setHome(h)
      })
      .catch(() => undefined) // the Apps hint just keeps the last known amount
  }, [me.householdId, onSignedOut, again])

  const todo = tasks?.filter((t) => t.status === 'todo') ?? []
  const toDoCount = todo.reduce((n, t) => n + t.count, 0)

  return (
    <Page>
      <PageHeader title="Today" sub={longDay(today)} />
      {error && !items && (
        <div className="mt-6">
          {online ? <ErrorNotice message={error} onRetry={() => setAgain((n) => n + 1)} /> : <Notice tone="todo">You’re offline. Today’s plan shows once you’re back online.</Notice>}
        </div>
      )}
      {!items && !error && <Loading shape="cards" />}
      {items && (
        <>
          <DayCard title="Today" day={today} items={items} />
          <DayCard title="Tomorrow" day={addDays(today, 1)} items={items} />
        </>
      )}

      {tasks && (
        <Card title="To do">
          <Rows>
            {todo.length === 0 ? (
              <Row icon={icons.tasks} label={<span className="font-semibold">All caught up</span>} hint="Nothing waiting on you" />
            ) : (
              todo.map((t) => (
                <Row key={t.key} icon={taskIcon(t)} label={<span className="font-semibold">{t.title}</span>} hint={t.detail ?? undefined} badge={t.count} href={t.link} />
              ))
            )}
          </Rows>
        </Card>
      )}

      {/* The sub apps (plan 3, decided 2026-12-03): a row each, with something live from it, a count, and a chevron. */}
      <Card title="Apps">
        <Rows>
          <Row
            icon={icons.budgetApp}
            label={<span className="font-semibold">Budget</span>}
            hint={home ? (home.leftToSpendCents >= 0 ? `${formatCents(home.leftToSpendCents)} left to spend` : `${formatCents(-home.leftToSpendCents)} over this month`) : 'Your money, month by month'}
            badge={toDoCount}
            href="#/home"
          />
        </Rows>
      </Card>
    </Page>
  )
}
