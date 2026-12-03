import { useCallback, useEffect, useState } from 'react'
import { ApiError, api, lifeApi, petsApi, type HomeSummary, type LifeTask, type Me, type PetsOverview } from './api'
import { MiniRing } from './BudgetHome'
import { formatCents } from './format'
import { icons } from './icons'
import { saved, useOnline, useResume } from './offline'
import { Card, CountBubble, ErrorNotice, GearLink, Loading, Notice, Page, PageHeader, Row, Rows } from './ui'

const taskIcon = (t: LifeTask) =>
  t.source === 'pets'
    ? icons.pets
    : t.source === 'people' || t.key.startsWith('money:')
    ? icons.people
    : t.key === 'review'
      ? icons.transactions
      : t.key.startsWith('paytasks')
        ? icons.payTasks
        : t.key.startsWith('upload')
          ? icons.upload
          : t.key === 'sync'
            ? icons.debit
            : t.key === 'income'
              ? icons.payday
              : icons.tasks

/** What Budget's widget says, for a screen reader: "$212.00 left to spend", "$56.13 over this month". */
function widgetLine(h: HomeSummary) {
  const left = h.safeToSpend ? h.safeToSpend.safeCents : h.leftToSpendCents
  return left < 0 ? `${formatCents(-left)} over this month` : `${formatCents(left)} ${h.safeToSpend ? 'safe to spend' : 'left to spend'}`
}

const longToday = () => new Date().toLocaleDateString('en-US', { weekday: 'long', month: 'long', day: 'numeric' })

/**
 * Home (Smooth Life plan 3, DECISIONS.md 334, 337): the app's front door, at the bare address. Tasks first (everything
 * from every app that needs you), then a widget for each app, half the screen wide, with the one thing that app is
 * about; tapping it opens the app: Budget, and Pets (DECISIONS.md 340). The gear opens Settings for the whole app. Today's and
 * tomorrow's timeline waits for the Days app.
 */
export default function HomeScreen({ me, onSignedOut }: { me: Me; onSignedOut: () => void }) {
  const [tasks, setTasks] = useState<LifeTask[] | null>(null)
  const [home, setHome] = useState<HomeSummary | null>(() => saved.home(me.householdId)?.summary ?? null)
  const [error, setError] = useState<string | null>(null)
  const [pets, setPets] = useState<PetsOverview | null>(null)
  const [again, setAgain] = useState(0)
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
  }, [me.householdId, onSignedOut, again])

  const todo = tasks?.filter((t) => t.status === 'todo') ?? []
  const budgetCount = todo.filter((t) => t.source === 'budget').reduce((n, t) => n + Math.max(t.count, 1), 0)
  const petsCount = todo.filter((t) => t.source === 'pets').length
  const nextCare = pets?.routines[0]

  return (
    <Page>
      <PageHeader title="Home" sub={longToday()} action={<GearLink href="#/more" label="Settings" />} />

      {error && !tasks && (
        <div className="mt-6">
          {online ? <ErrorNotice message={error} onRetry={() => setAgain((n) => n + 1)} /> : <Notice tone="todo">You’re offline. Tasks show once you’re back online.</Notice>}
        </div>
      )}
      {!tasks && !error && <Loading shape="list" />}

      {/* Anything that needs you, from every app (plan 4.3). Only what's waiting; done things drop off. */}
      {tasks && (
        <Card title="Tasks">
          <Rows>
            {todo.length === 0 ? (
              <Row icon={icons.tasks} label={<span className="font-semibold">All caught up</span>} hint="Nothing needs you right now" />
            ) : (
              todo.map((t) => (
                <Row key={t.key} icon={taskIcon(t)} label={<span className="font-semibold">{t.title}</span>} hint={t.detail ?? undefined} badge={t.count} href={t.link} />
              ))
            )}
          </Rows>
        </Card>
      )}

      {/* A widget per app, two to a row (DECISIONS.md 337). Each shows the app's main thing and opens it. */}
      <section aria-labelledby="apps-h" className="mt-6">
        <h2 id="apps-h" className="mb-2 px-2 text-sm font-semibold text-ink-soft">
          Apps
        </h2>
        <ul className="grid grid-cols-2 gap-4">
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
        </ul>
      </section>
    </Page>
  )
}
