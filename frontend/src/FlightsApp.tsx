import { Fragment, useCallback, useEffect, useState, type FormEvent, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import {
  ApiError,
  flightsApi,
  tripHref,
  reviewHref,
  type CrewDetail,
  type CrewListItem,
  type CrewReview,
  type CrewReviewPage,
  type FlightLeg,
  type FlightStats,
  type FlightsHome,
  type FriendTrip,
  type FriendTrips,
  type NextFlight,
  type NowInfo,
  type GoBack,
  type OvernightInfo,
  type OvernightListItem,
  type OvernightPlace,
  type OvernightRef,
  type PlaceKind,
  type StatsRange,
  type TripDay,
  type TripInfo,
  type TripMonth,
  type TripCrewMember,
  type TripSummary,
} from './api'
import { typeName } from './aircraft'
import { AppTasks } from './AppTasks'
import { ask } from './confirm'
import { shortDay } from './days'
import FlightsMap, { type MapLine, type MapPin, type Spot } from './FlightsMap'
import { formatCents } from './format'
import { icons } from './icons'
import { FLIGHTS_BACK, HOME_BACK } from './nav'
import { CommuteCard, CommuteSettingsCard } from './Commute'
import { PhaseSettingsCard } from './FlightLive'
import { LegScreen, LiveSettingsCard } from './NextFlight'
import { NowSection } from './FlightsNow'
import { PinHereButton } from './PinHere'
import { useNow, useSaveBriefings } from './legPhases'
import { Foldable, TripRail } from './TripProgress'
import { legTimes, releaseOf, reportOf, step } from './tripSteps'
import { useResume } from './offline'
import { fieldCls } from './pets'
import { Chips, Field } from './PetsParts'
import { Button, Card, Caret, ErrorNotice, Loading, Page, PageHeader, Pill, Row, Rows, Section, SectionTitle, sheetCls, smallBtn, smallBtnOn } from './ui'
import ScheduleScreen from './ScheduleScreen'
import { PersonalFlightScreen, PersonalFlightsSection } from './PersonalFlights'
import { FlightSearchScreen, TrackingSection } from './FlightSearch'

// Smooth Flights (Smooth Life plan 5.4, L5 and L6; DECISIONS.md 390–395): your trips with their days, legs, overnights, crew
// and pay; overnight pages kept across trips; the crew you've flown with and your reviews of them; and Stats. Maps use
// MapLibre (D9).

const message = (e: unknown) => (e instanceof Error ? e.message : 'Something went wrong.')
const pad = (n: number) => String(n).padStart(2, '0')
/** Minutes as hours:minutes, the way schedules print them (4:15). */
const hm = (m: number) => `${Math.floor(m / 60)}:${pad(Math.abs(m % 60))}`
/** The schedule's fleet code as people say it. */
const aircraftName = typeName
/** The types you can set a trip to before its planes are known (L13), as the server takes them. */
const AIRCRAFT_TYPES = ['CRJ200', 'CRJ550', 'CRJ700', 'E175']
const monthName = (y: number, m: number) => new Date(Date.UTC(y, m - 1, 1)).toLocaleDateString(undefined, { month: 'long', year: 'numeric', timeZone: 'UTC' })
const dayRange = (first: string, last: string) => (first === last ? shortDay(first) : `${shortDay(first)} – ${shortDay(last)}`)
const spotOf = (a: { lat: number | null; lon: number | null }): Spot | null => (a.lat != null && a.lon != null ? { lat: a.lat, lon: a.lon } : null)

function useFail(onSignedOut: () => void, setError: (s: string) => void) {
  return useCallback(
    (e: unknown) => {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(message(e))
    },
    [onSignedOut, setError],
  )
}

export default function FlightsApp({ onSignedOut }: { onSignedOut: () => void }) {
  // The app's route stays 'flights' from page to page, so this follows the address itself.
  const [hash, setHash] = useState(window.location.hash)
  useEffect(() => {
    const onHash = () => setHash(window.location.hash)
    window.addEventListener('hashchange', onHash)
    return () => window.removeEventListener('hashchange', onHash)
  }, [])
  const [page, a, b] = hash.replace(/^#\/flights\/?/, '').split('?')[0].split('/')
  if (page === 'trips') return <TripsScreen onSignedOut={onSignedOut} />
  if (page === 'past') return <TripsScreen past onSignedOut={onSignedOut} />
  if (page === 'friends') return <FriendsTripsScreen onSignedOut={onSignedOut} />
  if (page === 'personal') return <PersonalFlightScreen key={hash} onSignedOut={onSignedOut} />
  if (page === 'search') return <FlightSearchScreen />
  if (page === 'trip' && a && b) {
    const [y, m] = a.split('-').map(Number)
    return <TripScreen key={hash} year={y} month={m} tripKey={decodeURIComponent(b)} onSignedOut={onSignedOut} />
  }
  if (page === 'review' && a && b) {
    const [y, m] = a.split('-').map(Number)
    return <ReviewScreen key={hash} year={y} month={m} tripKey={decodeURIComponent(b)} onSignedOut={onSignedOut} />
  }
  if (page === 'crew' && a) return <CrewScreen key={a} id={a} onSignedOut={onSignedOut} />
  if (page === 'crew') return <CrewListScreen onSignedOut={onSignedOut} />
  if (page === 'overnight' && a) return <OvernightScreen key={a} id={a} onSignedOut={onSignedOut} />
  if (page === 'overnights') return <OvernightsScreen onSignedOut={onSignedOut} />
  if (page === 'stats') return <StatsScreen onSignedOut={onSignedOut} />
  if (page === 'schedule') return <ScheduleScreen onSignedOut={onSignedOut} />
  if (page === 'settings') return <SettingsScreen onSignedOut={onSignedOut} />
  if (page === 'leg' && a) return <LegScreen key={a} id={a} onSignedOut={onSignedOut} />
  return <FlightsHomeScreen onSignedOut={onSignedOut} />
}

// ---------------------------------------------------------------- home

function FlightsHomeScreen({ onSignedOut }: { onSignedOut: () => void }) {
  const [home, setHome] = useState<FlightsHome | null>(null)
  const [next, setNext] = useState<NextFlight | null>(null)
  const [now, setNow] = useState<NowInfo | null>(null)
  const [error, setError] = useState<string | null>(null)
  const fail = useFail(onSignedOut, setError)
  const load = useCallback(() => {
    flightsApi.next().then(setNext).catch(() => undefined)
    flightsApi.now().then(setNow).catch(() => undefined)
    return flightsApi.home().then(setHome).catch(fail)
  }, [fail])
  // The briefings for the next flight and the rest of its day stay on the phone, for flights without wifi (L8).
  useSaveBriefings(next)
  useEffect(() => {
    void load()
  }, [load])
  useResume(load)

  return (
    <Page>
      <PageHeader
        title="Flights"
        back={HOME_BACK}
        action={
          <span className="flex items-center gap-3">
            <AppTasks source="flights" name="Flights" />
            <a href="#/flights/settings" aria-label="Flights settings" className="neu-sm flex size-9 items-center justify-center rounded-full text-ink-soft">
            <svg viewBox="0 0 24 24" className="size-5" fill="none" stroke="currentColor" strokeWidth={1.8} aria-hidden>
              <circle cx="12" cy="12" r="3" />
              <path d="M19.4 15a1.7 1.7 0 0 0 .3 1.8l.1.1a2 2 0 1 1-2.8 2.8l-.1-.1a1.7 1.7 0 0 0-1.8-.3 1.7 1.7 0 0 0-1 1.5V21a2 2 0 1 1-4 0v-.1a1.7 1.7 0 0 0-1.1-1.5 1.7 1.7 0 0 0-1.8.3l-.1.1a2 2 0 1 1-2.8-2.8l.1-.1a1.7 1.7 0 0 0 .3-1.8 1.7 1.7 0 0 0-1.5-1H3a2 2 0 1 1 0-4h.1a1.7 1.7 0 0 0 1.5-1.1 1.7 1.7 0 0 0-.3-1.8l-.1-.1a2 2 0 1 1 2.8-2.8l.1.1a1.7 1.7 0 0 0 1.8.3H9a1.7 1.7 0 0 0 1-1.5V3a2 2 0 1 1 4 0v.1a1.7 1.7 0 0 0 1 1.5 1.7 1.7 0 0 0 1.8-.3l.1-.1a2 2 0 1 1 2.8 2.8l-.1.1a1.7 1.7 0 0 0-.3 1.8V9a1.7 1.7 0 0 0 1.5 1H21a2 2 0 1 1 0 4h-.1a1.7 1.7 0 0 0-1.5 1z" />
            </svg>
          </a>
          </span>
        }
      />
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      {!home && !error && <Loading label="Loading Flights" />}
      {home && !home.hasSchedule && (
        <a href="#/flights/schedule" className="mt-6 block">
          <Button>Upload a Schedule</Button>
        </a>
      )}
      {home?.hasSchedule && now && <NowSection now={now} next={next} onChanged={() => void load()} onError={fail} />}
      {home?.hasSchedule && now?.state === 'off' && home.leaveMinutes == null && !home.commute && (
        <p className="mt-2 px-1 text-xs text-ink-soft">
          <a href="#/flights/settings" className="font-semibold text-accent">
            Set your commute
          </a>{' '}
          to see when to leave on trip days.
        </p>
      )}
      {home && (
        <Card>
          <Rows>
            <Row icon={icons.plane} label={<span className="font-semibold">My Flights</span>} href="#/flights/trips" />
            <Row icon={icons.people} label={<span className="font-semibold">Friends Flights</span>} href="#/flights/friends" />
            <Row icon={icons.search} label={<span className="font-semibold">Flight Search</span>} href="#/flights/search" />
            <Row icon={icons.stats} label={<span className="font-semibold">Stats</span>} href="#/flights/stats" />
          </Rows>
        </Card>
      )}
    </Page>
  )
}

function SettingsScreen({ onSignedOut }: { onSignedOut: () => void }) {
  const [minutes, setMinutes] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [saved, setSaved] = useState(false)
  const [busy, setBusy] = useState(false)
  const fail = useFail(onSignedOut, setError)
  useEffect(() => {
    flightsApi
      .home()
      .then((h) => setMinutes(h.leaveMinutes == null ? '' : String(h.leaveMinutes)))
      .catch(fail)
  }, [fail])

  async function save(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setSaved(false)
    try {
      await flightsApi.settings(minutes?.trim() ? Number(minutes) : null)
      setSaved(true)
      setError(null)
    } catch (err) {
      fail(err)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Page>
      <PageHeader title="Flights Settings" back={FLIGHTS_BACK} />
      {error && <ErrorNotice message={error} />}
      {minutes == null && !error ? (
        <Loading label="Loading settings" />
      ) : (
        <form onSubmit={save} className="neu mt-6 rounded-3xl p-5">
          <Field label="Minutes before report you leave home">
            <input
              className={fieldCls}
              inputMode="numeric"
              value={minutes ?? ''}
              onChange={(e) => setMinutes(e.target.value.replace(/\D/g, '').slice(0, 3))}
              placeholder="For example 75"
              aria-describedby="leave-help"
            />
          </Field>
          <p id="leave-help" className="mt-2 text-xs text-ink-soft">Empty hides it. A train station below takes over.</p>
          <Button type="submit" disabled={busy} className="mt-4 w-full">
            {busy ? 'Saving…' : 'Save'}
          </Button>
          {saved && <p className="mt-2 text-center text-xs font-semibold text-good">Saved</p>}
        </form>
      )}
      <CommuteSettingsCard onError={fail} />
      <LiveSettingsCard onSignedOut={onSignedOut} />
      <PhaseSettingsCard onError={fail} />
    </Page>
  )
}

// ---------------------------------------------------------------- trips

function StatusPill({ trip }: { trip: TripSummary }) {
  if (trip.dropped) return <Pill>Dropped</Pill>
  if (trip.status === 'now') return <Pill tone="good">Now</Pill>
  if (trip.status === 'done') return <span className="text-xs text-ink-soft">Flown</span>
  return null
}

/**
 * My Trips (L13): the trips still to come (and the one you're on), soonest first, each with its pairing, dates and
 * equipment; past trips and the schedule upload at the bottom. Past trips: the ones flown, by month, newest first.
 */
function TripsScreen({ past = false, onSignedOut }: { past?: boolean; onSignedOut: () => void }) {
  const [months, setMonths] = useState<TripMonth[] | null>(null)
  const [thisMonth] = useState(() => new Date().toISOString().slice(0, 7))
  const [error, setError] = useState<string | null>(null)
  const fail = useFail(onSignedOut, setError)
  const load = useCallback(() => flightsApi.trips().then(setMonths).catch(fail), [fail])
  useEffect(() => {
    void load()
  }, [load])
  useResume(load)

  const coming = (months ?? []).flatMap((m) => m.trips).filter((t) => t.status !== 'done').sort((a, b) => a.report.localeCompare(b.report))
  const flown = (months ?? []).map((m) => ({ ...m, trips: m.trips.filter((t) => t.status === 'done') })).filter((m) => m.trips.length > 0)
  const row = (t: TripSummary, withEquipment: boolean) => (
    <Row
      key={`${t.year}-${t.month}-${t.key}`}
      icon={icons.plane}
      label={
        <span className="flex items-center gap-2">
          <span className={`font-semibold ${t.dropped ? 'line-through opacity-60' : ''}`}>{t.code}</span>
          <StatusPill trip={t} />
        </span>
      }
      hint={
        withEquipment
          ? [dayRange(t.firstDay, t.lastDay), (t.aircraft ?? []).map((a) => aircraftName(a) ?? a).join(', ')].filter(Boolean).join(' · ')
          : `${dayRange(t.firstDay, t.lastDay)} · ${t.legs} ${t.legs === 1 ? 'flight' : 'flights'}${t.overnights.length ? ` · ${t.overnights.join(' · ')}` : ''}`
      }
      value={<span className="text-xs">{hm(t.creditMinutes)}</span>}
      href={tripHref(t)}
    />
  )

  if (past)
    return (
      <Page>
        <PageHeader title="Past Trips" back={{ href: '#/flights/trips', label: 'My Flights' }} />
        {error && <ErrorNotice message={error} onRetry={() => void load()} />}
        {!months && !error && <Loading label="Loading trips" shape="list" />}
        {months && flown.length === 0 && (
          <Card>
            <p className="p-5 text-sm text-ink-soft">No trips flown yet.</p>
          </Card>
        )}
        {flown.map((m) => (
          <Card key={`${m.year}-${m.month}`} title={monthName(m.year, m.month)}>
            <Rows>{m.trips.map((t) => row(t, false))}</Rows>
          </Card>
        ))}
      </Page>
    )

  // Trips by the month they start, each month folding away; this month and next open (DECISIONS.md 455).
  const byMonth = new Map<string, TripSummary[]>()
  for (const t of coming) {
    const k = t.firstDay.slice(0, 7)
    byMonth.set(k, [...(byMonth.get(k) ?? []), t])
  }
  const openAtFirst = (k: string, i: number) => k <= thisMonth || i < 2

  return (
    <Page>
      <PageHeader title="My Flights" back={FLIGHTS_BACK} />
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      {!months && !error && <Loading label="Loading trips" shape="list" />}
      {months && (
        <Section title="Trips">
          {coming.length === 0 && (
            <p className="text-sm text-ink-soft">
              {months.length === 0 ? 'No trips yet. Upload a schedule below to see them here.' : "No trips coming up. Upload next month's schedule below when you have it."}
            </p>
          )}
          {[...byMonth.entries()].map(([k, trips], i) => (
            <MonthFold key={k} title={monthName(Number(k.slice(0, 4)), Number(k.slice(5, 7)))} count={trips.length} open={openAtFirst(k, i)}>
              <div className="neu overflow-hidden rounded-3xl">
                <Rows>{trips.map((t) => row(t, true))}</Rows>
              </div>
            </MonthFold>
          ))}
        </Section>
      )}
      {months && <PersonalFlightsSection onError={fail} />}
      {months && <TrackingSection onError={fail} />}
      {months && (
        <Card>
          <Rows>
            <Row icon={icons.days} label="Past Trips" href="#/flights/past" />
            <Row icon={icons.upload} label="Upload a Schedule" href="#/flights/schedule" />
          </Rows>
        </Card>
      )}
    </Page>
  )
}

/** A month of trips that folds away: its name, how many, and a caret. */
function MonthFold({ title, count, open: first, children }: { title: string; count: number; open: boolean; children: ReactNode }) {
  const [open, setOpen] = useState(first)
  return (
    <div className="mt-3 first:mt-0">
      <button type="button" onClick={() => setOpen(!open)} aria-expanded={open} className="flex w-full items-center justify-between gap-3 py-2 text-left">
        <span className="text-sm font-semibold">{title}</span>
        <span className="flex items-center gap-1.5 text-xs text-ink-soft tabular-nums">
          {count}
          <Caret open={open} />
        </span>
      </button>
      {open && children}
    </div>
  )
}

// ---------------------------------------------------------------- friends

/** Each friend's color, in a fixed order by name (never cycled): the chart colors, then gray (L13). */
const FRIEND_COLORS = ['var(--color-accent)', 'var(--color-chart-other)', 'var(--color-primary)', 'var(--color-chart-4)']
const friendColor = (i: number) => FRIEND_COLORS[i] ?? 'var(--color-ink-faint)'
const clock = (iso: string) => iso.slice(11, 16)

/** Where a friend is on their trip right now (L13), from the flights they share and their own live data. */
function friendStatus(t: FriendTrip): { title: string; line: string } | null {
  if (!t.legs) return null
  if (t.overnight) return { title: `On a layover in ${t.overnight}`, line: `Back ${shortDay(t.end.slice(0, 10))} at ${clock(t.end)}` }
  const today = new Date().toISOString().slice(0, 10)
  const day = t.legs.filter((l) => l.date === today && !l.cancelled)
  const moving = day.find((l) => l.phase === 'out' || l.phase === 'air' || l.phase === 'landed')
  if (moving)
    return moving.phase === 'landed'
      ? { title: `Just landed in ${moving.destination}`, line: `${moving.flight} from ${moving.origin}` }
      : {
          title: moving.phase === 'out' ? `Taxiing out of ${moving.origin}` : `In the air to ${moving.destination}`,
          line: `${moving.flight} ${moving.origin} → ${moving.destination} · lands ${moving.expectedIn ?? moving.arrival}${moving.deadhead ? ' · deadheading' : ''}`,
        }
  const done = day.filter((l) => l.phase === 'in')
  const next = day.find((l) => l.phase !== 'in')
  if (next) {
    const late = next.delayMinutes != null && next.delayMinutes >= 5 ? `, ${next.delayMinutes} min late` : ''
    return done.length > 0
      ? { title: `On a turn in ${next.origin}`, line: `Next: ${next.flight} to ${next.destination} at ${next.departure}${late}` }
      : { title: `Flying today from ${next.origin}`, line: `First: ${next.flight} to ${next.destination} at ${next.departure}${late}` }
  }
  return day.length > 0 ? { title: 'Done flying today', line: `Last in to ${day[day.length - 1].destination}` } : null
}

function FriendDot({ color }: { color: string }) {
  return <span aria-hidden className="inline-block size-2.5 shrink-0 rounded-full" style={{ background: color }} />
}

/**
 * Friends Flights (L13, DECISIONS.md 455): a Now card for each friend on a trip, then everyone's trips coming up, soonest
 * first, each marked with its friend's name and color, then their flights that aren't part of a trip; a chip per friend
 * when more than one shares.
 */
function FriendsTripsScreen({ onSignedOut }: { onSignedOut: () => void }) {
  const [friends, setFriends] = useState<FriendTrips[] | null>(null)
  const [only, setOnly] = useState<string>('all')
  const [error, setError] = useState<string | null>(null)
  const fail = useFail(onSignedOut, setError)
  const load = useCallback(() => flightsApi.friends().then(setFriends).catch(fail), [fail])
  useEffect(() => {
    void load()
  }, [load])
  useResume(load)

  const color = new Map((friends ?? []).map((f, i) => [f.friendId, friendColor(i)]))
  const solo = (friends ?? [])
    .filter((f) => only === 'all' || f.friendId === only)
    .flatMap((f) => (f.solo ?? []).map((l) => ({ f, l })))
    .sort((a, b) => `${a.l.date} ${a.l.departure}`.localeCompare(`${b.l.date} ${b.l.departure}`))
  async function follow(friendId: string, on: boolean) {
    setFriends((list) => list?.map((f) => (f.friendId === friendId ? { ...f, following: on } : f)) ?? null)
    try {
      await flightsApi.follow(friendId, on)
    } catch (e) {
      fail(e)
      void load()
    }
  }
  const shown = (friends ?? []).filter((f) => only === 'all' || f.friendId === only)
  const away = shown.flatMap((f) => f.trips.filter((t) => t.status === 'now').map((t) => ({ f, t })))
  const coming = shown.flatMap((f) => f.trips.filter((t) => t.status === 'upcoming').map((t) => ({ f, t }))).sort((a, b) => a.t.report.localeCompare(b.t.report))

  return (
    <Page>
      <PageHeader title="Friends Flights" back={FLIGHTS_BACK} />
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      {!friends && !error && <Loading label="Loading your friends' trips" shape="list" />}
      {friends?.length === 0 && (
        <p className="mt-6 px-1 text-sm text-ink-soft">Nobody shares their trips with you yet.</p>
      )}
      {friends && friends.length > 1 && (
        <Chips
          label="Whose trips"
          value={only}
          onChange={setOnly}
          options={[{ value: 'all', label: 'All' }, ...friends.map((f) => ({ value: f.friendId, label: f.name }))]}
        />
      )}
      {away.map(({ f, t }) => {
        const st = friendStatus(t)
        return (
          <Card key={`now-${f.friendId}-${t.key}`}>
            <a href={`#/friends/${f.friendId}`} className="block p-5">
              <span className="flex items-center gap-2 font-semibold">
                <FriendDot color={color.get(f.friendId)!} />
                {f.name}: {st ? st.title : 'on a trip'}
              </span>
              <span className="mt-1 block text-sm text-ink-soft">{st ? st.line : `${dayRange(t.firstDay, t.lastDay)} · back ${shortDay(t.end.slice(0, 10))} at ${clock(t.end)}`}</span>
            </a>
          </Card>
        )
      })}
      {friends && friends.some((f) => f.flights) && (
        <Card title="Follow Live">
          <Rows>
            {friends
              .filter((f) => f.flights)
              .map((f) => (
                <li key={f.friendId} className="flex items-center gap-3 px-5 py-3 text-sm">
                  <FriendDot color={color.get(f.friendId)!} />
                  <span className="flex-1">
                    <span className="font-semibold">{f.name}</span>
                    <span className="block text-xs text-ink-soft">A push when each of their flights lands</span>
                  </span>
                  <button
                    type="button"
                    role="switch"
                    aria-checked={!!f.following}
                    aria-label={`Follow ${f.name}'s flights`}
                    onClick={() => void follow(f.friendId, !f.following)}
                    className={f.following ? smallBtnOn : smallBtn}
                  >
                    {f.following ? 'Following' : 'Follow'}
                  </button>
                </li>
              ))}
          </Rows>
        </Card>
      )}
      {friends && friends.length > 0 && (
        <Card title="Trips">
          {coming.length === 0 ? (
            <p className="p-5 text-sm text-ink-soft">No trips coming up{only === 'all' ? '' : ` for ${shown[0]?.name}`}.</p>
          ) : (
            <Rows>
              {coming.map(({ f, t }) => (
                <Row
                  key={`${f.friendId}-${t.key}`}
                  icon={<span className="flex size-7 items-center justify-center"><FriendDot color={color.get(f.friendId)!} /></span>}
                  label={<span className="font-semibold">{f.name}</span>}
                  hint={`${dayRange(t.firstDay, t.lastDay)} · report ${clock(t.report)} · back ${clock(t.end)}`}
                  value={<span className="text-xs">{t.days} {t.days === 1 ? 'day' : 'days'}</span>}
                />
              ))}
            </Rows>
          )}
        </Card>
      )}
      {/* Their flights that aren't part of a work trip (DECISIONS.md 455), when they share their flights. */}
      {solo.length > 0 && (
        <Card title="Flights">
          <Rows>
            {solo.map(({ f, l }) => (
              <Row
                key={`${f.friendId}-${l.date}-${l.flight}`}
                icon={<span className="flex size-7 items-center justify-center"><FriendDot color={color.get(f.friendId)!} /></span>}
                label={<span className="font-semibold">{f.name} · {l.flight} {l.origin} → {l.destination}</span>}
                hint={[shortDay(l.date), `${l.departure}–${l.arrival}`, l.cancelled ? 'Cancelled' : l.phase === 'air' ? 'In the air' : l.phase === 'in' ? 'Arrived' : l.delayMinutes && l.delayMinutes >= 5 ? `${l.delayMinutes} min late` : null].filter(Boolean).join(' · ')}
              />
            ))}
          </Rows>
        </Card>
      )}
    </Page>
  )
}

/**
 * One flight. Its turn (the time on the ground before the next flight) sits centered on the line under it, between the two
 * flights it separates (DECISIONS.md 405); not under the last row, where there's no line.
 */
/** The tail a leg flies: the live one once it's known, else the schedule's. */
const tailOf = (l: FlightLeg) => l.flown?.tail ?? l.tail

function LegRow({ leg, next, after = false, done = false, wait = false }: { leg: FlightLeg; next: FlightLeg | null; after?: boolean; done?: boolean; wait?: boolean }) {
  // The plane's type once its tail is known (L13), else the planned one.
  const type = aircraftName(leg.flown?.aircraft ?? leg.aircraft)
  const f = leg.flown
  const tail = tailOf(leg)
  // A turn before the next flight (L13): roomier rows around it, and "Plane swap" when the next one is on another plane.
  const turn = next && leg.turnMinutes != null ? leg.turnMinutes : null
  const swap = turn != null && !!tail && !!tailOf(next!) && tail !== tailOf(next!)
  return (
    <li className={`relative flex items-start gap-3 px-5 text-sm ${after ? 'pt-6' : 'pt-3.5'} ${turn != null ? 'pb-6' : 'pb-3.5'} ${done ? 'opacity-50' : ''}`} {...step(done, wait)}>
      {f && <a href={`#/flights/leg/${f.id}`} className="absolute inset-0" aria-label={`Flight ${leg.flight}: live details`} />}
      <span className="w-12 shrink-0 pt-0.5 text-xs font-semibold tabular-nums text-ink-soft">{leg.flight}</span>
      <span className="min-w-0 flex-1">
        <span className="flex flex-wrap items-center gap-x-2 font-semibold">
          {leg.origin} → {leg.destination}
          {leg.deadhead && <span className="rounded-md bg-ink/[0.08] px-1.5 py-0.5 text-[10px] font-bold">DH</span>}
        </span>
        <span className="mt-0.5 block text-xs text-ink-soft">
          {leg.departure}–{leg.arrival} · {hm(leg.blockMinutes)}
          {leg.miles ? ` · ${leg.miles} mi` : ''}
        </span>
        {(tail || type) && (
          <span className="mt-0.5 block text-xs text-ink-soft">
            {tail && (
              <>
                <span className="font-semibold text-ink">{tail}</span> {f?.tail && f.tail !== leg.tail ? null : <span>(planned)</span>}
              </>
            )}
            {tail && type ? ' · ' : ''}
            {type}
            {f?.tailFrom ? <span className="font-semibold text-gold-ink"> · changed from {f.tailFrom}</span> : null}
          </span>
        )}
        {f && (f.out || f.in) && (
          <span className="mt-0.5 block text-xs text-ink-soft">
            Flown {f.out ?? '…'}–{f.in ?? '…'}
          </span>
        )}
        {f?.ron && f.ron !== 'no' && (
          <span className="mt-1 inline-block rounded-full bg-gold/20 px-2 py-0.5 text-[10px] font-bold text-gold-ink">{f.ron === 'yes' ? 'RON' : 'RON likely'}</span>
        )}
      </span>
      {turn != null && (
        <span
          className={`absolute bottom-0 left-1/2 z-10 -translate-x-1/2 translate-y-1/2 whitespace-nowrap rounded-full px-3 py-1 text-[11px] tabular-nums ring-1 ${swap ? 'bg-gold/20 font-semibold text-gold-ink ring-gold/30' : 'bg-surface text-ink-soft ring-ink/[0.07]'}`}
        >
          {swap ? 'Plane swap' : 'Turn'} {hm(turn)}
        </span>
      )}
    </li>
  )
}

/**
 * An overnight in its own card (L13, DECISIONS.md 441): the city, the hotel and how long, the van once you've typed it,
 * and, for a 24+ hour overnight, the report it runs to.
 */
function OvernightCard({ night, until }: { night: OvernightRef; until: TripDay | null }) {
  const long = until && night.night && until.date > addDays(night.night, 1)
  return (
    <Card title={`Overnight · ${night.city ? `${night.city} (${night.airport})` : night.airport}`}>
      <a href={`#/flights/overnight/${night.id}`} className="flex items-start gap-3 p-5">
        <span className="w-7 shrink-0">{icons.hotel}</span>
        <span className="min-w-0 flex-1">
          <span className="block font-semibold">{night.hotel ?? 'Hotel not listed yet'}</span>
          <span className="mt-0.5 block text-xs text-ink-soft">
            {night.layoverMinutes ? `${hm(night.layoverMinutes)} layover` : 'Layover'}
            {long && until ? ` · until ${shortDay(until.date)}, report ${until.report}` : ''}
          </span>
          {night.vanUtc && (
            <span className="mt-1.5 block text-sm">
              Van <span className="font-semibold">{new Date(night.vanUtc).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', hour12: false })}</span>
              {night.vanUtc && <span className="text-xs text-ink-soft"> · {shortDay(night.vanUtc.slice(0, 10))}</span>}
            </span>
          )}
        </span>
        <span className="text-ink-soft" aria-hidden>
          ›
        </span>
      </a>
    </Card>
  )
}

const addDays = (date: string, n: number) => {
  const d = new Date(date + 'T12:00:00Z')
  d.setUTCDate(d.getUTCDate() + n)
  return d.toISOString().slice(0, 10)
}

function TripScreen({ year, month, tripKey, onSignedOut }: { year: number; month: number; tripKey: string; onSignedOut: () => void }) {
  const [trip, setTrip] = useState<TripInfo | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [today] = useState(() => {
    const d = new Date()
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
  })
  const fail = useFail(onSignedOut, setError)
  const load = useCallback(() => flightsApi.trip(year, month, tripKey).then(setTrip).catch(fail), [year, month, tripKey, fail])
  useEffect(() => {
    void load()
  }, [load])
  const [picking, setPicking] = useState(false)
  const [saving, setSaving] = useState(false)
  const now = useNow(30_000)
  const pick = (type: string) => {
    setSaving(true)
    flightsApi
      .tripAircraft(year, month, tripKey, type)
      .then(load)
      .then(() => setPicking(false))
      .catch(fail)
      .finally(() => setSaving(false))
  }

  if (!trip)
    return (
      <Page>
        <PageHeader title="Trip" back={{ href: '#/flights/trips', label: 'My Flights' }} />
        {error ? <ErrorNotice message={error} onRetry={() => void load()} /> : <Loading label="Loading the trip" />}
      </Page>
    )

  const t = trip.trip
  const where = new Map(trip.airports.map((a) => [a.code, a]))
  const at = (code: string) => (where.get(code) ? spotOf(where.get(code)!) : null)
  const lines: MapLine[] = trip.days.flatMap((d) =>
    d.legs.flatMap((l) => {
      const from = at(l.origin)
      const to = at(l.destination)
      // Today's flights blue and on top, the rest gray (L13).
      return from && to && l.origin !== l.destination ? [{ from, to, kind: t.status === 'now' && d.date === today ? ('today' as const) : ('other' as const) }] : []
    }),
  )
  const pins: MapPin[] = trip.airports.flatMap((a) => {
    const s = spotOf(a)
    return s ? [{ at: s, label: a.code, kind: 'airport' as const, title: a.city ? `${a.code}, ${a.city}` : a.code }] : []
  })
  const missing = trip.airports.filter((a) => !spotOf(a)).map((a) => a.code)
  const worked = trip.days.filter((d) => !d.hotelDay)
  const p = trip.pay
  // What you're flying (L13): each leg's plane where its tail is known, else its planned type; deadheads left out. A trip
  // with a swapped plane lists both.
  const working = trip.days.flatMap((d) => d.legs.filter((l) => !l.deadhead))
  const equipment = [...new Set(working.map((l) => aircraftName(l.flown?.aircraft ?? l.aircraft)).filter((x): x is string => !!x))]
  // Until a tail is known, you can set the trip's type yourself; after that the planes say what it is.
  const canPick = !working.some((l) => l.flown?.tail)
  const planned = [...new Set(working.map((l) => l.aircraft))]
  const current = planned.length === 1 ? planned[0] : null

  return (
    <Page>
      <PageHeader title={`Trip ${t.code}`} sub={dayRange(t.firstDay, t.lastDay)} back={{ href: '#/flights/trips', label: 'My Flights' }} />
      {t.dropped && (
        <p className="mt-3 rounded-2xl bg-ink/[0.06] px-4 py-3 text-xs text-ink-soft">You dropped this trip.</p>
      )}
      <div className="mt-5">
        <FlightsMap lines={lines} pins={pins} bleed height={240} label={`Map of trip ${t.code}`} />
        {missing.length > 0 && <p className="mt-1.5 px-2 text-[11px] text-ink-soft">Not on the map: {missing.join(', ')}</p>}
      </div>

      <section className="mt-5 grid grid-cols-4 gap-2 text-center">
        <Tile label="Credit" value={hm(p?.creditMinutes ?? t.creditMinutes)} />
        {/* Pay after taxes in place of block (DECISIONS.md 405), when the trip has pay. */}
        {p ? <Tile label="Pay" value={wholeDollars(p.afterTaxCents)} /> : <Tile label="Block" value={hm(trip.blockMinutes)} />}
        <Tile label={t.days === 1 ? 'Day' : 'Days'} value={String(t.days)} />
        {canPick ? (
          <button type="button" aria-expanded={picking} onClick={() => setPicking((v) => !v)} className="text-center">
            <Tile label="Aircraft ▾" value={equipment.length > 0 ? equipment.join(', ') : '—'} />
          </button>
        ) : (
          <Tile label="Aircraft" value={equipment.length > 0 ? equipment.join(', ') : '—'} />
        )}
      </section>
      {picking && canPick && (
        // A temporary type for the trip (L13) until its tails are known; then each plane's FAA registry entry decides.
        <section className="neu mt-2 rounded-2xl px-4 py-3">
          <p className="text-xs font-semibold">What plane is this trip on?</p>
          <div className="mt-2 flex flex-wrap gap-1.5">
            {AIRCRAFT_TYPES.map((type) => (
              <button key={type} type="button" disabled={saving} aria-pressed={current === type} onClick={() => pick(type)} className={current === type ? smallBtnOn : smallBtn}>
                {aircraftName(type)}
              </button>
            ))}
          </div>
        </section>
      )}

      {/* In the order it happens (L13, DECISIONS.md 441): the commute, each day and its overnight, the commute home. A day at
          the hotel on a 24+ hour overnight is part of that overnight. */}
      {/* The progress line down the right (DECISIONS.md 453): done steps fade, done sections fold. */}
      <TripRail now={now}>
        {t.status !== 'done' && !t.dropped && worked[0] && (
          <Foldable done={now >= reportOf(worked[0])} title="Commute">
            <div {...step(now >= reportOf(worked[0]))}>
              <CommuteCard year={t.year} month={t.month} tripKey={t.key} part="out" />
            </div>
          </Foldable>
        )}

        {worked.map((d, i) => {
          const until = worked[i + 1] ?? null
          const dayDone = now >= releaseOf(d)
          const nightDone = until ? now >= reportOf(until) : dayDone
          return (
            <Fragment key={d.date}>
              <Foldable done={dayDone} title={dayTitle(d, d.date === today)}>
                <TripDayCard day={d} isToday={d.date === today} now={now} />
              </Foldable>
              {d.overnight && (
                <Foldable done={nightDone} title={`Overnight · ${d.overnight.city ?? d.overnight.airport}`}>
                  <div {...step(nightDone)}>
                    <OvernightCard night={d.overnight} until={until} />
                  </div>
                </Foldable>
              )}
            </Fragment>
          )
        })}

        {t.status !== 'done' && !t.dropped && worked.length > 0 && (
          <div {...step(now >= releaseOf(worked[worked.length - 1]) + 90 * 60_000)}>
            <CommuteCard year={t.year} month={t.month} tripKey={t.key} part="home" />
          </div>
        )}
      </TripRail>

      {trip.crew.length > 0 && (
        <Card
          title={t.status === 'upcoming' ? "Who You're Flying With" : 'Who You Flew With'}
          action={
            t.status !== 'upcoming' ? (
              <a href={reviewHref(t)} className="text-xs font-semibold text-accent">
                {trip.crew.every((c) => c.review) ? 'Your Reviews' : 'Review Your Crew'}
              </a>
            ) : undefined
          }
        >
          <ul className="divide-y divide-ink/[0.06]">
            {trip.crew.map((c) => (
              <li key={`${c.id}-${c.position}`}>
                <a href={`#/flights/crew/${c.id}`} className="flex items-start gap-3 px-5 py-3.5">
                  <span className="mt-0.5 w-7 shrink-0 text-xs font-bold text-ink-soft">{c.position}</span>
                  <span className="min-w-0 flex-1">
                    <span className="flex items-center gap-2">
                      <span className="font-semibold">{c.name}</span>
                      {c.review?.rating ? <Stars value={c.review.rating} /> : null}
                    </span>
                    <span className="block text-xs text-ink-soft">
                      {legsText(c.legs, trip.days)}
                      {c.tripsTogether > 1 ? ` · ${c.tripsTogether} trips together` : ''}
                    </span>
                    {c.review && !c.review.skipped && reviewText(c.review) && <span className="mt-1 block text-xs">{reviewText(c.review)}</span>}
                    {!c.review && c.past && <PastNote past={c.past} />}
                  </span>
                </a>
              </li>
            ))}
          </ul>
          <p className="px-5 pb-4 text-[11px] text-ink-soft">Only you can see these.</p>
        </Card>
      )}

      {p && (
        <Section title="Pay for This Trip">
          {p.live && p.scheduledTotalCents != null && (
            <p className="mb-1 rounded-2xl bg-good/10 px-3 py-2 text-xs font-semibold text-good">
              Updated from real times: {p.totalCents >= p.scheduledTotalCents ? '+' : '−'}
              {formatCents(Math.abs(p.totalCents - p.scheduledTotalCents))}
            </p>
          )}
          <div className="-mx-5">
          <Rows>
            <Row label="Credit" hint={hm(p.creditMinutes ?? t.creditMinutes)} value={formatCents(p.creditCents)} />
            {p.overtimeCents > 0 && <Row label="Overtime" value={formatCents(p.overtimeCents)} />}
            <Row label="Boarding Pay" value={formatCents(p.boardingCents)} />
            {!!p.holdingCents && <Row label="Holding" value={formatCents(p.holdingCents)} />}
            <Row label="Per Diem" hint={`${hm(p.tafbMinutes)} away at ${formatCents(p.perDiemCentsPerHour)} an hour`} value={formatCents(p.perDiemCents)} />
            <Row label={<span className="font-semibold">Before Taxes</span>} value={formatCents(p.totalCents)} />
            <Row
              label={<span className="font-semibold">After Taxes</span>}
              hint={
                p.flatNetPercent != null
                  ? `A flat ${p.flatNetPercent}% until you add pay stubs`
                  : `About ${formatCents(p.totalCents - p.afterTaxCents)} in taxes`
              }
              value={formatCents(p.afterTaxCents)}
            />
          </Rows>
          </div>
        </Section>
      )}
    </Page>
  )
}

/** "All flights", "Flight 1" or "Flights 1–3", counting the trip's flights in order. */
function legsText(legs: string, days: TripDay[]) {
  const seqs = legs.split(',').map(Number)
  const all = days.flatMap((d) => d.legs.map((l) => l.seq))
  if (all.length > 0 && all.every((s) => seqs.includes(s))) return 'All flights'
  if (seqs.length === 1) return `Flight ${seqs[0]}`
  const run = seqs.every((s, i) => i === 0 || s === seqs[i - 1] + 1)
  return run ? `Flights ${seqs[0]}–${seqs[seqs.length - 1]}` : `Flights ${seqs.join(', ')}`
}

const wholeDollars = (cents: number) => '$' + Math.round(cents / 100).toLocaleString('en-US')

function Tile({ label, value, sub }: { label: string; value: string; sub?: string }) {
  return (
    <div className="neu-sm rounded-2xl px-2 py-3">
      <span className="block text-[11px] text-ink-soft">{label}</span>
      <span className="block text-base font-bold tabular-nums">{value}</span>
      {sub && <span className="block text-[10px] text-ink-soft">{sub}</span>}
    </div>
  )
}

/** A day of the trip (L13): report first, the flights, then release, duty and credit after the last one. */
const dayTitle = (day: TripDay, isToday: boolean) =>
  `${isToday ? 'Today · ' : ''}${new Date(day.date + 'T00:00:00').toLocaleDateString(undefined, { weekday: 'long', month: 'short', day: 'numeric' })}`

function TripDayCard({ day, isToday, now }: { day: TripDay; isToday: boolean; now: number }) {
  return (
    <Card title={dayTitle(day, isToday)}>
      <p className="px-5 pt-4 pb-1 text-sm">
        Report <span className="font-semibold tabular-nums">{day.report}</span>
      </p>
      <Rows>
        {day.legs.map((l, i, all) => (
          <LegRow
            key={l.seq}
            leg={l}
            next={all[i + 1] ?? null}
            after={i > 0 && all[i - 1].turnMinutes != null}
            done={now >= legTimes(day.date, l).end}
            // On a turn: the flight before it is done and this one hasn't left.
            wait={i > 0 && now >= legTimes(day.date, all[i - 1]).end && now < legTimes(day.date, l).start}
          />
        ))}
      </Rows>
      <p className="border-t border-ink/[0.07] px-5 py-3.5 text-xs text-ink-soft">
        Release <span className="font-semibold text-ink tabular-nums">{day.release}</span> · Duty {hm(day.dutyMinutes)} · Credit {hm(day.creditMinutes)}
      </p>
    </Card>
  )
}

// ---------------------------------------------------------------- crew (owner-only) and crew review (L6)

/** Filled stars for a rating, the rest faint. */
function Stars({ value }: { value: number }) {
  return (
    <span className="whitespace-nowrap text-gold-ink" role="img" aria-label={`${value} of 5 stars`}>
      {'★'.repeat(value)}
      <span className="text-ink/20">{'★'.repeat(5 - value)}</span>
    </span>
  )
}

/** "Great to fly with · Knows every diner." */
const reviewText = (r: CrewReview) => [...r.tags, r.notes].filter(Boolean).join(' · ')

/** Your notes from an earlier trip: "Thu, Dec 3: Great to fly with · Knows every diner." */
function PastNote({ past }: { past: CrewReview }) {
  return (
    <span className="mt-1 block rounded-xl bg-gold/15 px-2.5 py-1.5 text-xs text-ink">
      <span className="font-semibold">Flew together {past.firstDay ? shortDay(past.firstDay) : past.code}</span>
      {past.rating ? (
        <>
          {' '}
          <Stars value={past.rating} />
        </>
      ) : null}
      {reviewText(past) && <span className="block text-ink-soft">{reviewText(past)}</span>}
    </span>
  )
}

function CrewListScreen({ onSignedOut }: { onSignedOut: () => void }) {
  const [crew, setCrew] = useState<CrewListItem[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const fail = useFail(onSignedOut, setError)
  const load = useCallback(() => flightsApi.crew().then(setCrew).catch(fail), [fail])
  useEffect(() => {
    void load()
  }, [load])

  return (
    <Page>
      <PageHeader title="Crew" back={{ href: '#/flights/stats', label: 'Stats' }} />
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      {!crew && !error && <Loading label="Loading crew" shape="list" />}
      {crew?.length === 0 && (
        <Card>
          <p className="p-5 text-sm text-ink-soft">No crew yet.</p>
        </Card>
      )}
      {crew && crew.length > 0 && (
        <Card>
          <Rows>
            {crew.map((c) => (
              <Row
                key={c.id}
                icon={icons.people}
                label={
                  <span className="flex items-center gap-2">
                    <span className="truncate font-semibold">{c.name}</span>
                    {c.rating ? <Stars value={c.rating} /> : null}
                  </span>
                }
                hint={[
                  c.positions,
                  `${c.trips} ${c.trips === 1 ? 'trip' : 'trips'}`,
                  c.next ? `next ${shortDay(c.next)}` : c.last ? `last ${shortDay(c.last)}` : null,
                  c.tags.slice(0, 2).join(', ') || null,
                ]
                  .filter(Boolean)
                  .join(' · ')}
                href={`#/flights/crew/${c.id}`}
              />
            ))}
          </Rows>
          <p className="px-5 pb-4 text-[11px] text-ink-soft">Only you can see these.</p>
        </Card>
      )}
    </Page>
  )
}

function CrewScreen({ id, onSignedOut }: { id: string; onSignedOut: () => void }) {
  const [person, setPerson] = useState<CrewDetail | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [merging, setMerging] = useState(false)
  const fail = useFail(onSignedOut, setError)
  const load = useCallback(() => flightsApi.crewMember(id).then(setPerson).catch(fail), [id, fail])
  useEffect(() => {
    void load()
  }, [load])
  const [today] = useState(() => {
    const d = new Date()
    return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
  })

  return (
    <Page>
      <PageHeader title={person?.name ?? 'Crew'} back={{ href: '#/flights/crew', label: 'Crew' }} />
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      {!person && !error && <Loading label="Loading" shape="list" />}
      {person && (
        <Card title="Trips Together">
          <ul className="divide-y divide-ink/[0.06]">
            {person.trips.map((t) => {
              const r = t.review
              const started = t.firstDay <= today
              return (
                <li key={`${t.year}-${t.month}-${t.key}`} className="px-5 py-3.5">
                  <a href={tripHref(t)} className="flex items-center gap-3">
                    <span className="w-6 shrink-0">{icons.plane}</span>
                    <span className="min-w-0 flex-1">
                      <span className="block font-semibold">{t.code}</span>
                      <span className="block text-xs text-ink-soft">
                        {dayRange(t.firstDay, t.lastDay)} · {t.position}
                      </span>
                    </span>
                    {r?.rating ? <Stars value={r.rating} /> : null}
                  </a>
                  {started && (
                    <p className="mt-1.5 pl-9 text-xs">
                      {r && !r.skipped && reviewText(r) && <span className="block text-ink">{reviewText(r)}</span>}
                      {r?.skipped && <span className="text-ink-soft">Skipped · </span>}
                      <a href={reviewHref(t)} className="font-semibold text-accent">
                        {r && !r.skipped ? 'Edit your notes' : 'Write a review'}
                      </a>
                    </p>
                  )}
                </li>
              )
            })}
          </ul>
        </Card>
      )}
      {person && (
        <div className="mt-4 px-1">
          <button type="button" className="text-sm font-semibold text-accent" onClick={() => setMerging(true)}>
            Same person as someone else?
          </button>
        </div>
      )}
      {person && merging && (
        <MergeSheet
          person={person}
          onClose={() => setMerging(false)}
          onMerged={(p) => {
            setPerson(p)
            setMerging(false)
          }}
          onError={fail}
        />
      )}
    </Page>
  )
}

/** Picks another entry for the same person and merges it into this one (it can't be split again). */
function MergeSheet({ person, onClose, onMerged, onError }: { person: CrewDetail; onClose: () => void; onMerged: (p: CrewDetail) => void; onError: (e: unknown) => void }) {
  const [crew, setCrew] = useState<CrewListItem[] | null>(null)
  const [find, setFind] = useState('')
  const [busy, setBusy] = useState(false)
  useEffect(() => {
    flightsApi.crew().then(setCrew).catch(onError)
  }, [onError])
  const others = (crew ?? []).filter((c) => c.id !== person.id && c.name.toLowerCase().includes(find.trim().toLowerCase()))

  async function merge(other: CrewListItem) {
    if (!(await ask(`Merge ${other.name} into ${person.name}? Their trips and notes move here, and this can't be undone.`, { yes: 'Merge' }))) return
    setBusy(true)
    try {
      onMerged(await flightsApi.mergeCrew(person.id, other.id))
    } catch (e) {
      onError(e)
    } finally {
      setBusy(false)
    }
  }

  return createPortal(
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/40" onClick={onClose}>
      <div className={sheetCls} onClick={(e) => e.stopPropagation()} role="dialog" aria-label={`Merge into ${person.name}`}>
        <h2 className="text-lg font-bold">Who else is {person.name}?</h2>
        <input className={`${fieldCls} mt-3`} value={find} onChange={(e) => setFind(e.target.value)} placeholder="Search names" aria-label="Search names" />
        {!crew && <Loading label="Loading crew" shape="list" />}
        {crew && others.length === 0 && <p className="mt-4 text-sm text-ink-soft">No one else{find.trim() ? ' by that name' : ''}.</p>}
        <ul className="mt-3 max-h-[45vh] divide-y divide-ink/[0.06] overflow-y-auto">
          {others.map((c) => (
            <li key={c.id}>
              <button type="button" disabled={busy} onClick={() => void merge(c)} className="flex w-full items-center justify-between gap-3 py-3 text-left disabled:opacity-50">
                <span>
                  <span className="block font-semibold">{c.name}</span>
                  <span className="block text-xs text-ink-soft">
                    {c.positions} · {c.trips} {c.trips === 1 ? 'trip' : 'trips'}
                  </span>
                </span>
                <span className="text-xs font-semibold text-accent">Merge</span>
              </button>
            </li>
          ))}
        </ul>
        <button type="button" onClick={onClose} className="mt-3 w-full rounded-2xl bg-ink/[0.07] py-2.5 text-sm font-semibold text-ink-soft">
          Cancel
        </button>
      </div>
    </div>,
    document.body,
  )
}

function ReviewScreen({ year, month, tripKey, onSignedOut }: { year: number; month: number; tripKey: string; onSignedOut: () => void }) {
  const [page, setPage] = useState<CrewReviewPage | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const fail = useFail(onSignedOut, setError)
  const load = useCallback(() => flightsApi.review(year, month, tripKey).then(setPage).catch(fail), [year, month, tripKey, fail])
  useEffect(() => {
    void load()
  }, [load])
  const trip = { year, month, key: tripKey }
  const left = page ? page.people.length - page.done : 0

  async function skipRest() {
    setBusy(true)
    try {
      await flightsApi.skipRest(trip)
      await load()
    } catch (e) {
      fail(e)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Page>
      <PageHeader
        title="Review Your Crew"
        sub={page ? `Trip ${page.trip.code} · ${dayRange(page.trip.firstDay, page.trip.lastDay)}` : undefined}
        back={{ href: tripHref(trip), label: page ? `Trip ${page.trip.code}` : 'Trip' }}
      />
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      {!page && !error && <Loading label="Loading the crew" />}
      {page && page.people.length === 0 && (
        <Card>
          <p className="p-5 text-sm text-ink-soft">No crew list for this trip.</p>
        </Card>
      )}
      {page && page.people.length > 0 && (
        <>
          <p className="mt-4 px-1 text-sm text-ink-soft">
            {left === 0 ? 'All done.' : `${page.done} of ${page.people.length} done.`} Tags, notes and stars are only for you. Skip anyone you like.
          </p>
          {page.people.map((p) => (
            <ReviewCard key={p.id} person={p} trip={trip} quickTags={page.quickTags} onSaved={load} onError={fail} />
          ))}
          {left > 0 ? (
            <Button kind="secondary" className="mt-5" disabled={busy} onClick={() => void skipRest()}>
              Skip the rest
            </Button>
          ) : (
            <a href={tripHref(trip)} className="mt-5 block text-center text-sm font-semibold text-accent">
              Back to the trip
            </a>
          )}
        </>
      )}
    </Page>
  )
}

/** One person on the review page: tags, notes and stars, saved when you tap Save. */
function ReviewCard({
  person,
  trip,
  quickTags,
  onSaved,
  onError,
}: {
  person: TripCrewMember
  trip: { year: number; month: number; key: string }
  quickTags: string[]
  onSaved: () => Promise<unknown>
  onError: (e: unknown) => void
}) {
  const r = person.review
  const [tags, setTags] = useState<string[]>(r?.tags ?? [])
  const [notes, setNotes] = useState(r?.notes ?? '')
  const [rating, setRating] = useState<number | null>(r?.rating ?? null)
  const [extra, setExtra] = useState('')
  const [open, setOpen] = useState(!r)
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)
  const choices = [...quickTags, ...tags.filter((t) => !quickTags.some((q) => q.toLowerCase() === t.toLowerCase()))]
  const has = (t: string) => tags.some((x) => x.toLowerCase() === t.toLowerCase())
  const toggle = (t: string) => setTags((now) => (now.some((x) => x.toLowerCase() === t.toLowerCase()) ? now.filter((x) => x.toLowerCase() !== t.toLowerCase()) : [...now, t]))

  async function save(skipped: boolean) {
    setBusy(true)
    setProblem(null)
    const all = extra.trim() && !has(extra.trim()) ? [...tags, extra.trim()] : tags
    try {
      await flightsApi.saveReview(trip, person.id, skipped ? { tags: [], notes: null, rating: null, skipped: true } : { tags: all, notes: notes.trim() || null, rating, skipped: false })
      setExtra('')
      if (skipped) {
        setTags([])
        setNotes('')
        setRating(null)
      } else setTags(all)
      setOpen(false)
      await onSaved()
    } catch (e) {
      if (e instanceof ApiError && e.status === 400) setProblem(e.message)
      else onError(e)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Card>
      <div className="p-5">
        <div className="flex items-start gap-3">
          <span className="mt-0.5 w-7 shrink-0 text-xs font-bold text-ink-soft">{person.position}</span>
          <span className="min-w-0 flex-1">
            <a href={`#/flights/crew/${person.id}`} className="block font-semibold">
              {person.name}
            </a>
            {person.past && <PastNote past={person.past} />}
          </span>
          {!open && (
            <button type="button" className="shrink-0 text-xs font-semibold text-accent" onClick={() => setOpen(true)}>
              {r?.skipped ? 'Review anyway' : 'Edit'}
            </button>
          )}
        </div>
        {!open && r && (
          <p className="mt-2 pl-10 text-sm">
            {r.skipped ? (
              <span className="text-ink-soft">Skipped</span>
            ) : (
              <>
                {r.rating ? <Stars value={r.rating} /> : null} <span>{reviewText(r)}</span>
              </>
            )}
          </p>
        )}
        {open && (
          <div className="mt-3">
            <div className="flex flex-wrap gap-2" role="group" aria-label={`Tags for ${person.name}`}>
              {choices.map((t) => (
                <button key={t} type="button" aria-pressed={has(t)} onClick={() => toggle(t)} className={has(t) ? smallBtnOn : smallBtn}>
                  {t}
                </button>
              ))}
            </div>
            <input
              className={`${fieldCls} mt-2`}
              value={extra}
              maxLength={40}
              onChange={(e) => setExtra(e.target.value)}
              onKeyDown={(e) => {
                if (e.key !== 'Enter' || !extra.trim()) return
                e.preventDefault()
                if (!has(extra.trim())) setTags([...tags, extra.trim()])
                setExtra('')
              }}
              placeholder="Your own tag, like From Denver"
              aria-label="Your own tag"
            />
            <textarea
              className={`${fieldCls} mt-2`}
              rows={2}
              value={notes}
              maxLength={2000}
              onChange={(e) => setNotes(e.target.value)}
              placeholder="Notes for next time"
              aria-label={`Notes on ${person.name}`}
            />
            <div className="mt-2 flex items-center gap-1" role="radiogroup" aria-label="Your rating">
              {[1, 2, 3, 4, 5].map((n) => (
                <button
                  key={n}
                  type="button"
                  role="radio"
                  aria-checked={rating === n}
                  aria-label={`${n} ${n === 1 ? 'star' : 'stars'}`}
                  onClick={() => setRating(rating === n ? null : n)}
                  className={`px-0.5 text-2xl leading-none ${rating && n <= rating ? 'text-gold' : 'text-ink/20'}`}
                >
                  ★
                </button>
              ))}
              <span className="ml-2 text-[11px] text-ink-soft">Private, optional</span>
            </div>
            {problem && <p className="mt-2 text-sm font-semibold text-danger">{problem}</p>}
            <div className="mt-3 flex gap-2">
              <button type="button" disabled={busy} onClick={() => void save(false)} className={`${smallBtnOn} flex-1 py-2.5 text-sm`}>
                Save
              </button>
              <button type="button" disabled={busy} onClick={() => void save(true)} className={`${smallBtn} flex-1 py-2.5 text-sm`}>
                Skip
              </button>
            </div>
          </div>
        )}
      </div>
    </Card>
  )
}

// ---------------------------------------------------------------- overnights

const AMENITIES: { value: string; label: string }[] = [
  { value: 'gym', label: 'Gym' },
  { value: 'pool', label: 'Pool' },
  { value: 'breakfast', label: 'Breakfast' },
  { value: 'shuttle', label: 'Shuttle' },
  { value: 'laundry', label: 'Laundry' },
  { value: 'kitchenette', label: 'Kitchenette' },
]
const KINDS: { value: PlaceKind; label: string }[] = [
  { value: 'food', label: 'Food' },
  { value: 'coffee', label: 'Coffee' },
  { value: 'gym', label: 'Gym' },
  { value: 'walk', label: 'Walk' },
  { value: 'shop', label: 'Shop' },
  { value: 'other', label: 'Other' },
]
const GO_BACK: { value: GoBack | 'none'; label: string }[] = [
  { value: 'yes', label: 'Yes' },
  { value: 'maybe', label: 'Maybe' },
  { value: 'no', label: 'No' },
  { value: 'none', label: 'Not sure' },
]
const goBackText = { yes: 'Go back', maybe: 'Maybe go back', no: "Don't go back" }

function OvernightsScreen({ onSignedOut }: { onSignedOut: () => void }) {
  const [list, setList] = useState<OvernightListItem[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const fail = useFail(onSignedOut, setError)
  const load = useCallback(() => flightsApi.overnights().then(setList).catch(fail), [fail])
  useEffect(() => {
    void load()
  }, [load])
  useResume(load)
  const coming = list?.filter((o) => o.next) ?? []
  const past = list?.filter((o) => !o.next) ?? []

  const rows = (items: OvernightListItem[]) => (
    <Rows>
      {items.map((o) => (
        <Row
          key={o.id}
          icon={icons.hotel}
          label={
            <span>
              <span className="font-semibold">{o.city ?? o.airport}</span> <span className="text-xs text-ink-soft">{o.airport}</span>
            </span>
          }
          hint={[
            o.hotel ?? 'Hotel not listed',
            o.next ? `next ${shortDay(o.next)}` : o.nights ? `${o.nights} ${o.nights === 1 ? 'night' : 'nights'}` : null,
            o.places ? `${o.places} ${o.places === 1 ? 'place' : 'places'}` : null,
          ]
            .filter(Boolean)
            .join(' · ')}
          href={`#/flights/overnight/${o.id}`}
        />
      ))}
    </Rows>
  )

  return (
    <Page>
      <PageHeader title="Hotels" back={{ href: '#/flights/stats', label: 'Stats' }} />
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      {!list && !error && <Loading label="Loading overnights" shape="list" />}
      {list?.length === 0 && (
        <Card>
          <p className="p-5 text-sm text-ink-soft">No hotels yet.</p>
        </Card>
      )}
      {coming.length > 0 && <Card title="Coming Up">{rows(coming)}</Card>}
      {past.length > 0 && <Card title="Where You've Stayed">{rows(past)}</Card>}
    </Page>
  )
}

function mapsLink(name: string, spot: Spot | null, near: string) {
  const q = encodeURIComponent(name)
  return spot ? `https://maps.apple.com/?ll=${spot.lat},${spot.lon}&q=${q}` : `https://maps.apple.com/?q=${q}&near=${encodeURIComponent(near)}`
}

function OvernightScreen({ id, onSignedOut }: { id: string; onSignedOut: () => void }) {
  const [o, setO] = useState<OvernightInfo | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [pinning, setPinning] = useState(false)
  const [editing, setEditing] = useState<OvernightPlace | 'new' | null>(null)
  const [notes, setNotes] = useState<{ phone: string; notes: string } | null>(null)
  const [busy, setBusy] = useState(false)
  const fail = useFail(onSignedOut, setError)
  const load = useCallback(() => flightsApi.overnight(id).then(setO).catch(fail), [id, fail])
  useEffect(() => {
    void load()
  }, [load])

  async function save(change: Partial<{ amenities: string[]; shuttlePhone: string | null; notes: string | null; lat: number | null; lon: number | null }>) {
    if (!o) return
    setBusy(true)
    try {
      setO(
        await flightsApi.updateOvernight(o.id, {
          amenities: o.amenities,
          shuttlePhone: o.shuttlePhone,
          notes: o.notes,
          lat: o.lat,
          lon: o.lon,
          ...change,
        }),
      )
      setError(null)
    } catch (e) {
      fail(e)
    } finally {
      setBusy(false)
    }
  }

  if (!o)
    return (
      <Page>
        <PageHeader title="Overnight" back={{ href: '#/flights/overnights', label: 'Hotels' }} />
        {error ? <ErrorNotice message={error} onRetry={() => void load()} /> : <Loading label="Loading the overnight" />}
      </Page>
    )

  const hotelSpot = spotOf(o)
  const near = o.city ?? o.airport
  const pins: MapPin[] = [
    ...(hotelSpot ? [{ at: hotelSpot, label: o.hotel ?? 'Hotel', kind: 'hotel' as const }] : []),
    ...o.places.flatMap((p) => (spotOf(p) ? [{ at: spotOf(p)!, label: p.name, kind: 'place' as const }] : [])),
  ]
  const center = hotelSpot ?? spotOf(o.where)

  return (
    <Page>
      <PageHeader title={o.city ? `${o.city}` : o.airport} sub={`${o.airport} · ${o.hotel ?? 'Hotel not listed'}`} back={{ href: '#/flights/overnights', label: 'Hotels' }} />
      {error && <ErrorNotice message={error} />}

      <div className="mt-5">
        <FlightsMap
          bleed
          pins={pins}
          center={pins.length === 0 && center ? center : undefined}
          zoom={pins.length === 0 && center ? (hotelSpot ? 14 : 12) : pins.length === 1 ? 14 : undefined}
          height={260}
          label={`Map of ${near}`}
          onPick={
            pinning
              ? (s) => {
                  setPinning(false)
                  void save({ lat: s.lat, lon: s.lon })
                }
              : undefined
          }
        />
        <div className="mt-2 flex flex-wrap items-center gap-2 px-1">
          <button type="button" className={pinning ? smallBtnOn : smallBtn} onClick={() => setPinning((v) => !v)} disabled={busy}>
            {pinning ? 'Tap the map where the hotel is' : hotelSpot ? 'Move the Hotel Pin' : 'Pin the Hotel'}
          </button>
          <PinHereButton overnightId={o.id} label="Pin Where I Am" onPinned={() => void flightsApi.overnight(o.id).then(setO).catch(fail)} />
          {o.hotel && (
            <a className={smallBtn} href={mapsLink(o.hotel, hotelSpot, near)} target="_blank" rel="noreferrer">
              Open in Maps
            </a>
          )}
        </div>
      </div>

      <Card title="Hotel">
        <div className="p-5">
          <span className="block text-xs font-semibold text-ink-soft">Amenities</span>
          <div className="mt-1.5 flex flex-wrap gap-2" role="group" aria-label="Amenities">
            {AMENITIES.map((a) => {
              const on = o.amenities.includes(a.value)
              return (
                <button
                  key={a.value}
                  type="button"
                  aria-pressed={on}
                  disabled={busy}
                  className={on ? smallBtnOn : smallBtn}
                  onClick={() => void save({ amenities: on ? o.amenities.filter((x) => x !== a.value) : [...o.amenities, a.value] })}
                >
                  {a.label}
                </button>
              )
            })}
          </div>
          {notes ? (
            <form
              className="mt-4"
              onSubmit={(e) => {
                e.preventDefault()
                void save({ shuttlePhone: notes.phone.trim() || null, notes: notes.notes.trim() || null }).then(() => setNotes(null))
              }}
            >
              <Field label="Shuttle phone">
                <input className={fieldCls} inputMode="tel" value={notes.phone} onChange={(e) => setNotes({ ...notes, phone: e.target.value })} maxLength={30} />
              </Field>
              <Field label="Notes">
                <textarea className={fieldCls} rows={4} value={notes.notes} onChange={(e) => setNotes({ ...notes, notes: e.target.value })} maxLength={2000} />
              </Field>
              <div className="mt-3 flex gap-2">
                <Button type="submit" disabled={busy} className="flex-1">
                  Save
                </Button>
                <button type="button" className="rounded-2xl bg-ink/[0.07] px-4 text-sm font-semibold text-ink-soft" onClick={() => setNotes(null)}>
                  Cancel
                </button>
              </div>
            </form>
          ) : (
            <div className="mt-4 text-sm">
              {o.shuttlePhone && (
                <p>
                  Shuttle:{' '}
                  <a className="font-semibold text-accent" href={`tel:${o.shuttlePhone.replace(/[^\d+]/g, '')}`}>
                    {o.shuttlePhone}
                  </a>
                </p>
              )}
              {o.notes ? <p className="mt-1 whitespace-pre-line">{o.notes}</p> : !o.shuttlePhone && <p className="text-ink-soft">No notes yet.</p>}
              <button type="button" className="mt-2 text-sm font-semibold text-accent" onClick={() => setNotes({ phone: o.shuttlePhone ?? '', notes: o.notes ?? '' })}>
                {o.notes || o.shuttlePhone ? 'Edit Notes' : 'Add Notes'}
              </button>
            </div>
          )}
        </div>
      </Card>

      <Card
        title="Places"
        action={
          <button type="button" className="text-xs font-semibold text-accent" onClick={() => setEditing('new')}>
            Add a Place
          </button>
        }
      >
        {o.places.length === 0 ? (
          <p className="p-5 text-sm text-ink-soft">No places saved yet.</p>
        ) : (
          <Rows>
            {o.places.map((p) => (
              <Row
                key={p.id}
                label={
                  <span className="flex flex-wrap items-center gap-2">
                    <span className="font-semibold">{p.name}</span>
                    <span className="text-xs text-ink-soft">{KINDS.find((k) => k.value === p.kind)?.label}</span>
                    {p.goBack && <Pill tone={p.goBack === 'yes' ? 'good' : p.goBack === 'no' ? 'danger' : undefined}>{goBackText[p.goBack]}</Pill>}
                  </span>
                }
                hint={p.notes ?? undefined}
                onClick={() => setEditing(p)}
              />
            ))}
          </Rows>
        )}
      </Card>

      {o.stays.length > 0 && (
        <Card title="Your Nights Here">
          <Rows>
            {o.stays.map((s) => (
              <Row key={`${s.night}-${s.key}`} label={shortDay(s.night)} hint={`Trip ${s.code}${s.layoverMinutes ? ` · ${hm(s.layoverMinutes)} layover` : ''}`} href={tripHref(s)} />
            ))}
          </Rows>
        </Card>
      )}

      {o.otherHotels.length > 0 && (
        <Card title={`Other Hotels in ${near}`}>
          <Rows>
            {o.otherHotels.map((x) => (
              <Row key={x.id} icon={icons.hotel} label={x.hotel ?? 'Hotel not listed'} hint={x.places ? `${x.places} places saved` : undefined} href={`#/flights/overnight/${x.id}`} />
            ))}
          </Rows>
        </Card>
      )}

      {editing && (
        <PlaceSheet
          overnight={o}
          place={editing === 'new' ? null : editing}
          onClose={() => setEditing(null)}
          onSaved={() => {
            setEditing(null)
            void load()
          }}
          onError={fail}
        />
      )}
    </Page>
  )
}

function PlaceSheet({
  overnight,
  place,
  onClose,
  onSaved,
  onError,
}: {
  overnight: OvernightInfo
  place: OvernightPlace | null
  onClose: () => void
  onSaved: () => void
  onError: (e: unknown) => void
}) {
  const [name, setName] = useState(place?.name ?? '')
  const [kind, setKind] = useState<PlaceKind>(place?.kind ?? 'food')
  const [notes, setNotes] = useState(place?.notes ?? '')
  const [goBack, setGoBack] = useState<GoBack | 'none'>(place?.goBack ?? 'none')
  const [spot, setSpot] = useState<Spot | null>(place ? spotOf(place) : null)
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)
  const around = spotOf(overnight) ?? spotOf(overnight.where)

  async function submit(e: FormEvent) {
    e.preventDefault()
    if (!name.trim()) return setProblem('Give the place a name.')
    setBusy(true)
    const input = { name: name.trim(), kind, notes: notes.trim() || null, lat: spot?.lat ?? null, lon: spot?.lon ?? null, goBack: goBack === 'none' ? null : goBack }
    try {
      if (place) await flightsApi.updatePlace(place.id, input)
      else await flightsApi.addPlace(overnight.id, input)
      onSaved()
    } catch (err) {
      if (err instanceof ApiError && err.status === 400) setProblem(err.message)
      else onError(err)
    } finally {
      setBusy(false)
    }
  }

  async function remove() {
    if (!place || !(await ask(`Remove ${place.name}?`, { yes: 'Remove', danger: true }))) return
    setBusy(true)
    try {
      await flightsApi.removePlace(place.id)
      onSaved()
    } catch (err) {
      onError(err)
    } finally {
      setBusy(false)
    }
  }

  return createPortal(
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/40" onClick={onClose}>
      <form className={sheetCls} onClick={(e) => e.stopPropagation()} onSubmit={submit} aria-label={place ? 'Edit Place' : 'Add a Place'}>
        <h2 className="text-lg font-bold">{place ? 'Edit Place' : 'Add a Place'}</h2>
        <Field label="Name">
          <input className={fieldCls} value={name} onChange={(e) => setName(e.target.value)} maxLength={80} placeholder="The taco place" />
        </Field>
        <Field label="What kind">
          <Chips options={KINDS} value={kind} onChange={setKind} label="What kind" />
        </Field>
        <Field label="Notes">
          <textarea className={fieldCls} rows={2} value={notes} onChange={(e) => setNotes(e.target.value)} maxLength={1000} placeholder="Two blocks north" />
        </Field>
        <Field label="Go back?">
          <Chips options={GO_BACK} value={goBack} onChange={setGoBack} label="Go back?" />
        </Field>
        <div className="mt-4">
          <span className="block text-xs font-semibold text-ink-soft">Where it is: tap the map{spot ? ' to move the pin' : ''}</span>
          <div className="mt-1.5">
            <FlightsMap
              bleed
              pins={spot ? [{ at: spot, label: name.trim() || 'Here', kind: 'place' }] : []}
              center={spot ? undefined : (around ?? undefined)}
              zoom={spot ? 15 : 14}
              height={200}
              label="Pick where the place is"
              onPick={setSpot}
            />
          </div>
          {spot && (
            <button type="button" className="mt-1 text-xs font-semibold text-accent" onClick={() => setSpot(null)}>
              Clear the pin
            </button>
          )}
        </div>
        {problem && <p className="mt-3 text-sm font-semibold text-danger">{problem}</p>}
        <Button type="submit" disabled={busy} className="mt-5 w-full">
          {place ? 'Save' : 'Add'}
        </Button>
        <div className="mt-2 flex gap-2">
          <button type="button" onClick={onClose} className="flex-1 rounded-2xl bg-ink/[0.07] py-2.5 text-sm font-semibold text-ink-soft">
            Cancel
          </button>
          {place && (
            <button type="button" onClick={() => void remove()} disabled={busy} className="flex-1 rounded-2xl bg-danger/10 py-2.5 text-sm font-semibold text-danger">
              Remove
            </button>
          )}
        </div>
      </form>
    </div>,
    document.body,
  )
}

// ---------------------------------------------------------------- stats

const RANGES: { value: StatsRange; label: string }[] = [
  { value: 'month', label: 'This Month' },
  { value: 'year', label: 'This Year' },
  { value: '12m', label: '12 Months' },
  { value: 'all', label: 'All Time' },
]
const RANGE_KEY = 'flights.stats.range'
const loadRange = (): StatsRange => {
  const v = localStorage.getItem(RANGE_KEY)
  return v === 'month' || v === 'year' || v === 'all' ? v : '12m'
}

function StatsScreen({ onSignedOut }: { onSignedOut: () => void }) {
  const [range, setRange] = useState<StatsRange>(loadRange)
  const [stats, setStats] = useState<FlightStats | null>(null)
  const [error, setError] = useState<string | null>(null)
  const fail = useFail(onSignedOut, setError)
  const load = useCallback(() => flightsApi.stats(range).then(setStats).catch(fail), [range, fail])
  useEffect(() => {
    void load()
  }, [load])

  function pick(r: StatsRange) {
    localStorage.setItem(RANGE_KEY, r)
    setStats(null)
    setRange(r)
  }

  const s = stats
  const most = s?.airports[0]?.visits ?? 1
  const pins: MapPin[] =
    s?.airports.flatMap((a) =>
      spotOf(a) ? [{ at: spotOf(a)!, label: a.code, kind: 'visit' as const, size: 12 + 22 * Math.sqrt(a.visits / most), title: `${a.code}${a.city ? `, ${a.city}` : ''}: ${a.visits} ${a.visits === 1 ? 'visit' : 'visits'}` }] : [],
    ) ?? []
  const byCode = new Map(s?.airports.map((a) => [a.code, a]))
  const lines: MapLine[] =
    s?.routes.flatMap((r) => {
      const a = byCode.get(r.from)
      const b = byCode.get(r.to)
      return a && b && spotOf(a) && spotOf(b) ? [{ from: spotOf(a)!, to: spotOf(b)!, times: r.times }] : []
    }) ?? []

  return (
    <Page>
      <PageHeader title="Stats" back={FLIGHTS_BACK} />
      <Card>
        <Rows>
          <Row icon={icons.people} label={<span className="font-semibold">Crew</span>} href="#/flights/crew" />
          <Row icon={icons.hotel} label={<span className="font-semibold">Hotels</span>} href="#/flights/overnights" />
        </Rows>
      </Card>
      <div className="mt-4">
        <Chips options={RANGES} value={range} onChange={pick} label="Time range" />
      </div>
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      {!s && !error && <Loading label="Working out your stats" />}
      {s && s.flights + s.deadheads === 0 && (
        <p className="mt-6 px-1 text-sm text-ink-soft">Nothing flown in this range yet.</p>
      )}
      {s && s.flights + s.deadheads > 0 && (
        <>
          <section className="mt-5 grid grid-cols-3 gap-2 text-center" aria-label="Totals">
            <Tile label="Flights" value={String(s.flights)} sub={s.deadheads ? `+ ${s.deadheads} deadhead` : undefined} />
            <Tile label="Block Hours" value={hm(s.blockMinutes)} />
            <Tile label="Credit" value={hm(s.creditMinutes)} />
            <Tile label="Duty Days" value={String(s.dutyDays)} />
            <Tile label="Days Away" value={String(s.daysAway)} />
            <Tile label="Miles" value={s.miles.toLocaleString()} />
          </section>

          <section className="mt-8">
            <SectionTitle title="Everywhere You've Been" />
            <FlightsMap pins={pins} lines={lines} bleed height={300} label="Map of the airports you've flown to, sized by visits, with your routes" />
          </section>

          <Section title="Records">
            <div className="-mx-5">
            <Rows>
              {s.longest && <Row label="Longest Flight" hint={`${s.longest.flight} · ${shortDay(s.longest.date)}`} value={`${s.longest.origin}–${s.longest.destination} · ${s.longest.miles} mi`} />}
              {s.shortest && <Row label="Shortest Flight" hint={`${s.shortest.flight} · ${shortDay(s.shortest.date)}`} value={`${s.shortest.origin}–${s.shortest.destination} · ${s.shortest.miles} mi`} />}
              {s.longestDuty && <Row label="Longest Duty Day" hint={`Trip ${s.longestDuty.code} · ${shortDay(s.longestDuty.date)}`} value={hm(s.longestDuty.dutyMinutes)} />}
            </Rows>
            </div>
          </Section>

          <StatList title="Airports" items={s.airports.slice(0, 10).map((a) => ({ label: `${a.code}${a.city ? ` · ${a.city}` : ''}`, hint: a.first === a.last ? shortDay(a.first) : `${shortDay(a.first)} to ${shortDay(a.last)}`, value: `${a.visits}×` }))} />
          <StatList title="Where You Overnight" items={s.overnightCities.map((c) => ({ label: c.label, value: `${c.count} ${c.count === 1 ? 'night' : 'nights'}` }))} />
          <StatList title="Hotels" items={s.overnightHotels.map((c) => ({ label: c.label, value: `${c.count} ${c.count === 1 ? 'night' : 'nights'}` }))} />
          {s.personal && (
            <StatList
              title="Personal Travel"
              items={[
                { label: 'Flights', value: String(s.personal.flights) },
                { label: 'Miles', value: s.personal.miles.toLocaleString() },
              ]}
            />
          )}
          <StatList title="Routes You Fly Most" items={s.routes.map((r) => ({ label: `${r.from} – ${r.to}`, hint: r.miles ? `${r.miles} mi` : undefined, value: `${r.times}×` }))} />
          <StatList title="Aircraft" items={s.aircraft.map((c) => ({ label: aircraftName(c.label) ?? c.label, value: `${c.count} ${c.count === 1 ? 'flight' : 'flights'}` }))} />
          <StatList title="Tails You've Flown Most" items={s.tails.map((c) => ({ label: c.label, value: `${c.count}×` }))} />

          {s.months.length > 0 && (
            <Section title="By Month">
              <div className="-mx-1 overflow-x-auto">
                <table className="w-full text-right text-xs tabular-nums">
                  <thead className="text-ink-soft">
                    <tr>
                      <th className="px-2 py-1 text-left font-semibold">Month</th>
                      <th className="px-2 py-1 font-semibold">Flights</th>
                      <th className="px-2 py-1 font-semibold">Block</th>
                      <th className="px-2 py-1 font-semibold">Credit</th>
                      <th className="px-2 py-1 font-semibold">Duty Days</th>
                      <th className="px-2 py-1 font-semibold">Away</th>
                    </tr>
                  </thead>
                  <tbody>
                    {s.months.map((m) => (
                      <tr key={`${m.year}-${m.month}`} className="border-t border-ink/[0.07]">
                        <td className="px-2 py-1.5 text-left font-semibold">{new Date(Date.UTC(m.year, m.month - 1, 1)).toLocaleDateString(undefined, { month: 'short', year: 'numeric', timeZone: 'UTC' })}</td>
                        <td className="px-2 py-1.5">{m.flights}</td>
                        <td className="px-2 py-1.5">{hm(m.blockMinutes)}</td>
                        <td className="px-2 py-1.5">{hm(m.creditMinutes)}</td>
                        <td className="px-2 py-1.5">{m.dutyDays}</td>
                        <td className="px-2 py-1.5">{m.daysAway}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            </Section>
          )}

          <StatList title="Crew You've Flown With Most" items={s.crew.map((c) => ({ label: c.label, value: `${c.count} ${c.count === 1 ? 'trip' : 'trips'}` }))} note="Only you can see this." />
        </>
      )}
    </Page>
  )
}

function StatList({ title, items, note }: { title: string; items: { label: string; hint?: string; value: ReactNode }[]; note?: string }) {
  if (items.length === 0) return null
  return (
    <Section title={title}>
      <div className="-mx-5">
        <Rows>
          {items.map((i) => (
            <Row key={i.label} label={i.label} hint={i.hint} value={<span className="text-xs">{i.value}</span>} />
          ))}
        </Rows>
      </div>
      {note && <p className="text-[11px] text-ink-soft">{note}</p>}
    </Section>
  )
}
