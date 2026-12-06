import { useCallback, useEffect, useState } from 'react'
import { ApiError, api, flightsApi, lifeApi, mine, petsApi, type FlightsHome, type HomeSummary, type LifeTask, type Me, type PetsOverview, type Timeline } from './api'
import { addDays, dayLabel, isoDay, lastDay, timeText } from './days'
import { MiniRing } from './BudgetHome'
import { formatCents } from './format'
import { icons, taskIcon } from './icons'
import { saved, useOnline, useResume } from './offline'
import { myCare } from './pets'
import { Card, CountBubble, ErrorNotice, GearLink, Loading, Remember, Notice, Page, PageHeader, Row, Rows } from './ui'

/** What Budget's widget says, for a screen reader: "$212.00 left to spend", "$56.13 over this month". */
function widgetLine(h: HomeSummary) {
  const left = h.safeToSpend ? h.safeToSpend.safeCents : h.leftToSpendCents
  return left < 0 ? `${formatCents(-left)} over this month` : `${formatCents(left)} ${h.safeToSpend ? 'safe to spend' : 'left to spend'}`
}

/** Flights' widget: the next flight today while you're on a trip, else your next trip and its report. */
function flightWidget(f: FlightsHome | null): { title: string; sub: string; extra?: string } | null {
  if (!f) return null
  if (f.now && f.today) {
    const now = new Date()
    const hhmm = `${String(now.getHours()).padStart(2, '0')}:${String(now.getMinutes()).padStart(2, '0')}`
    const leg = f.today.legs.find((l) => l.departure >= hhmm)
    return leg
      ? { title: `${leg.origin} → ${leg.destination}`, sub: `${leg.flight} at ${leg.departure}`, extra: leg.tail ?? undefined }
      : { title: f.today.overnight ? `Overnight in ${f.today.overnight.city ?? f.today.overnight.airport}` : 'Done flying today', sub: `Trip ${f.now.code}` }
  }
  if (f.next) {
    const day = new Date(f.next.firstDay + 'T00:00:00').toLocaleDateString(undefined, { weekday: 'short', month: 'short', day: 'numeric' })
    return { title: `Trip ${f.next.code}`, sub: `${day} · report ${f.next.report.slice(11, 16)}`, extra: f.leaveBy ? `Leave by ${f.leaveBy}` : undefined }
  }
  return null
}

const longToday = () => new Date().toLocaleDateString('en-US', { weekday: 'long', month: 'long', day: 'numeric' })

/**
 * Home (Smooth Life plan 3, DECISIONS.md 334, 337): the app's front door, at the bare address. Tasks first (everything
 * from every app that needs you), then a widget for each app, half the screen wide, with the one thing that app is
 * about; tapping it opens the app: Budget, Pets (DECISIONS.md 340), Days (DECISIONS.md 370), which shows what's next
 * today and tomorrow, Quests (DECISIONS.md 384), with your next to-do, and Flights (DECISIONS.md 390), with the flight
 * you're on today or your next trip. The gear opens Settings for the whole app.
 */
export default function HomeScreen({ me, onSignedOut }: { me: Me; onSignedOut: () => void }) {
  const [tasks, setTasks] = useState<LifeTask[] | null>(null)
  const [home, setHome] = useState<HomeSummary | null>(() => saved.home(me.householdId)?.summary ?? null)
  const [error, setError] = useState<string | null>(null)
  const [pets, setPets] = useState<PetsOverview | null>(null)
  const [flights, setFlights] = useState<FlightsHome | null>(null)
  const [soon, setSoon] = useState<Timeline | null>(null)
  const [stamp, setStamp] = useState('') // when it loaded, as "2026-12-04T15:30", for what's still to come
  const [again, setAgain] = useState(0)
  const [localToday] = useState(() => isoDay(new Date()))
  const online = useOnline()
  useResume(useCallback(() => setAgain((n) => n + 1), []))

  useEffect(() => {
    lifeApi
      .tasks()
      .then((t) => {
        setError(null)
        setTasks(t)
      })
      .catch((e: unknown) => {
        if (e instanceof ApiError && e.status === 401) return onSignedOut()
        setError(e instanceof Error ? e.message : 'Something went wrong.')
      })
    api
      .homeSummary()
      .then((h) => {
        saved.setHome(me.householdId, h)
        setHome(h)
      })
      .catch(() => undefined) // the widget keeps the last known amount
    petsApi
      .overview()
      .then(setPets)
      .catch(() => undefined) // the widget shows its plain line
    flightsApi
      .home()
      .then(setFlights)
      .catch(() => undefined) // the widget shows its plain line
    const from = isoDay(new Date())
    lifeApi
      .timeline(from, addDays(from, 1))
      .then((t) => {
        const now = new Date()
        setStamp(`${isoDay(now)}T${String(now.getHours()).padStart(2, '0')}:${String(now.getMinutes()).padStart(2, '0')}`)
        setSoon(t)
      })
      .catch(() => undefined) // the widget shows its plain line
  }, [me.householdId, onSignedOut, again])

  // Yours, due this week or with no day (DECISIONS.md 384). Later ones and snoozed ones wait in Quests.
  const today = soon?.today ?? localToday
  const weekEnd = addDays(today, 6)
  const open = tasks?.filter((t) => t.status === 'todo' && mine(t)) ?? []
  const todo = open.filter((t) => !t.due || t.due <= weekEnd)
  const later = open.length - todo.length
  const todos = open.filter((t) => t.source === 'quests')
  const todosNow = todos.filter((t) => t.due && t.due <= today).length
  const nextTodo = todos.find((t) => t.due) ?? todos[0]
  const budgetCount = todo.filter((t) => t.source === 'budget').reduce((n, t) => n + Math.max(t.count, 1), 0)
  const petsCount = todo.filter((t) => t.source === 'pets').length
  const flightsCount = todo.filter((t) => t.source === 'flights').length
  const nextCare = pets ? myCare(pets)[0] : undefined
  // Days: what's on today and tomorrow, from now on; something already going (a trip) counts until it ends.
  const upcoming = soon?.items.filter((i) => (i.allDay ? lastDay(i) >= soon.today : (i.end ?? i.start) >= stamp)) ?? []
  const nextUp = upcoming.find((i) => !i.allDay) ?? upcoming[0]

  const flightLine = flightWidget(flights)

  return (
    <Page>
      <PageHeader title="Home" sub={longToday()} action={<GearLink href="#/more" label="Settings" />} />

      {error && !tasks && (
        <div className="mt-6">
          {online ? <ErrorNotice message={error} onRetry={() => setAgain((n) => n + 1)} /> : <Notice tone="todo">You’re offline. Tasks show once you’re back online.</Notice>}
        </div>
      )}
      {!tasks && !error && <Loading shape="list" id="home.tasks" />}

      {/* Anything that needs you, from every app (plan 4.3). Only what's waiting; done things drop off. */}
      {tasks && (
        <Remember id="home.tasks">
          <Card title="Tasks">
            <Rows>
              {todo.length === 0 ? (
                <Row icon={icons.tasks} label={<span className="font-semibold">All caught up</span>} hint="Nothing needs you right now" />
              ) : (
                todo.map((t) => (
                  <Row key={t.key} icon={taskIcon(t)} label={<span className="font-semibold">{t.title}</span>} hint={t.detail ?? undefined} badge={t.count} href={t.link} />
                ))
              )}
              {later > 0 && <Row icon={icons.quests} label={<span className="font-semibold">{later} more later</span>} hint="In Quests" href="#/quests" />}
            </Rows>
          </Card>
        </Remember>
      )}

      {/* A widget per app, two to a row, all the same size (DECISIONS.md 337, 373). Each shows the app's main thing and opens it. */}
      <section aria-labelledby="apps-h" className="mt-6">
        <h2 id="apps-h" className="mb-2 px-2 text-sm font-semibold text-ink-soft">
          Apps
        </h2>
        <ul className="grid auto-rows-fr grid-cols-2 gap-4">
          <li>
            <a
              href="#/home"
              aria-label={`Budget${home ? `, ${widgetLine(home)}` : ''}${budgetCount ? `, ${budgetCount} to do` : ''}`}
              className="neu flex h-full flex-col rounded-3xl p-4"
            >
              <span className="flex items-center gap-2">
                <span className="w-7 shrink-0">{icons.budgetApp}</span>
                <span className="min-w-0 flex-1 truncate text-sm font-semibold">Budget</span>
                <CountBubble n={budgetCount} small />
              </span>
              <span className="mt-3 block">
                {home ? <MiniRing s={home} /> : <span className="block py-10 text-center text-xs text-ink-soft">Your money, month by month</span>}
              </span>
            </a>
          </li>
          <li>
            <a
              href="#/pets"
              aria-label={`Pets${nextCare ? `, next: ${nextCare.name}, ${nextCare.next.label}` : ''}${petsCount ? `, ${petsCount} to do` : ''}`}
              className="neu flex h-full flex-col rounded-3xl p-4"
            >
              <span className="flex items-center gap-2">
                <span className="w-7 shrink-0">{icons.pets}</span>
                <span className="min-w-0 flex-1 truncate text-sm font-semibold">Pets</span>
                <CountBubble n={petsCount} small />
              </span>
              {/* The care that's next (plan 5.1): what, for whom, and when. */}
              <span className="mt-3 block min-w-0">
                {nextCare && pets ? (
                  <>
                    <span className="block truncate text-sm font-semibold">{nextCare.name}</span>
                    <span className="block truncate text-xs text-ink-soft">{nextCare.petIds.map((id) => pets.pets.find((p) => p.id === id)?.name).filter(Boolean).join(', ') || 'Household'}</span>
                    <span className={`mt-1 block text-xs font-semibold ${nextCare.next.daysUntil < 0 ? 'text-danger' : nextCare.next.daysUntil === 0 ? 'text-gold-ink' : 'text-ink-soft'}`}>
                      {nextCare.next.label}
                    </span>
                  </>
                ) : (
                  <span className="block py-4 text-center text-xs text-ink-soft">{pets && pets.pets.length ? 'Add their care' : 'Your pets and their care'}</span>
                )}
              </span>
            </a>
          </li>
          <li>
            <a
              href="#/days"
              aria-label={`Days${nextUp && soon ? `, next: ${nextUp.title}, ${dayLabel(nextUp.start.slice(0, 10) < soon.today ? soon.today : nextUp.start.slice(0, 10), soon.today)}` : ''}`}
              className="neu flex h-full flex-col rounded-3xl p-4"
            >
              <span className="flex items-center gap-2">
                <span className="w-7 shrink-0">{icons.days}</span>
                <span className="min-w-0 flex-1 truncate text-sm font-semibold">Days</span>
              </span>
              {/* What's next today or tomorrow (plan 5.2), and how much else. */}
              <span className="mt-3 block min-w-0">
                {nextUp && soon ? (
                  <>
                    <span className="block truncate text-sm font-semibold">{nextUp.title}</span>
                    <span className="block truncate text-xs text-ink-soft">
                      {dayLabel(nextUp.start.slice(0, 10) < soon.today ? soon.today : nextUp.start.slice(0, 10), soon.today)}
                      {nextUp.allDay || nextUp.start.slice(0, 10) < soon.today ? '' : ` · ${timeText(nextUp.start)}`}
                    </span>
                    {upcoming.length > 1 && <span className="mt-1 block text-xs font-semibold text-ink-soft">{upcoming.length - 1} more today and tomorrow</span>}
                  </>
                ) : (
                  <span className="block py-4 text-center text-xs text-ink-soft">{soon ? 'Nothing today or tomorrow' : 'Your calendar, with everything in it'}</span>
                )}
              </span>
            </a>
          </li>
          <li>
            <a
              href="#/quests"
              aria-label={`Quests${nextTodo ? `, next: ${nextTodo.title}` : ''}${todosNow ? `, ${todosNow} to do` : ''}`}
              className="neu flex h-full flex-col rounded-3xl p-4"
            >
              <span className="flex items-center gap-2">
                <span className="w-7 shrink-0">{icons.quests}</span>
                <span className="min-w-0 flex-1 truncate text-sm font-semibold">Quests</span>
                <CountBubble n={todosNow} small />
              </span>
              {/* Your next to-do (plan 5.3), when it's due, and how much is on your list. */}
              <span className="mt-3 block min-w-0">
                {nextTodo ? (
                  <>
                    <span className="block truncate text-sm font-semibold">{nextTodo.title}</span>
                    <span className={`block truncate text-xs ${nextTodo.due && nextTodo.due < today ? 'font-semibold text-danger' : 'text-ink-soft'}`}>
                      {!nextTodo.due ? 'Whenever' : nextTodo.due < today ? 'Overdue' : dayLabel(nextTodo.due, today)}
                    </span>
                    <span className="mt-1 block text-xs font-semibold text-ink-soft">
                      {open.length} {open.length === 1 ? 'task' : 'tasks'} in all
                    </span>
                  </>
                ) : (
                  <span className="block py-4 text-center text-xs text-ink-soft">{tasks ? 'Add a to-do' : 'Your tasks and to-dos'}</span>
                )}
              </span>
            </a>
          </li>
          <li>
            <a href="#/flights" aria-label={`Flights${flightLine ? `, ${flightLine.title}, ${flightLine.sub}` : ''}${flightsCount ? `, ${flightsCount} to do` : ''}`} className="neu flex h-full flex-col rounded-3xl p-4">
              <span className="flex items-center gap-2">
                <span className="w-7 shrink-0">{icons.plane}</span>
                <span className="min-w-0 flex-1 truncate text-sm font-semibold">Flights</span>
                <CountBubble n={flightsCount} small />
              </span>
              {/* Today's next flight while you're on a trip, or your next trip and when you report (plan 3). */}
              <span className="mt-3 block min-w-0">
                {flightLine ? (
                  <>
                    <span className="block truncate text-sm font-semibold">{flightLine.title}</span>
                    <span className="block truncate text-xs text-ink-soft">{flightLine.sub}</span>
                    {flightLine.extra && <span className="mt-1 block truncate text-xs font-semibold text-gold-ink">{flightLine.extra}</span>}
                  </>
                ) : (
                  <span className="block py-4 text-center text-xs text-ink-soft">{flights && !flights.hasSchedule ? 'Upload a schedule' : 'Your trips and overnights'}</span>
                )}
              </span>
            </a>
          </li>
        </ul>
      </section>
    </Page>
  )
}
