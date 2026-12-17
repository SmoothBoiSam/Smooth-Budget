import { useCallback, useEffect, useState, type FormEvent, type ReactNode } from 'react'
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
  type NextFlight,
  type GoBack,
  type OvernightInfo,
  type OvernightListItem,
  type OvernightPlace,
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
import { CommuteCard, CommuteLine, CommuteSettingsCard } from './Commute'
import { ServiceSettingsCard } from './FlightLive'
import { LegScreen, LiveSettingsCard, NextFlightCard } from './NextFlight'
import { useResume } from './offline'
import { fieldCls } from './pets'
import { Chips, Field } from './PetsParts'
import { Button, Card, ErrorNotice, Loading, Page, PageHeader, Pill, Row, Rows, sheetCls, smallBtn, smallBtnOn } from './ui'
import ScheduleScreen from './ScheduleScreen'

// Smooth Flights (Smooth Life plan 5.4, L5 and L6; DECISIONS.md 390–395): your trips with their days, legs, overnights, crew
// and pay; overnight pages kept across trips; the crew you've flown with and your reviews of them; and Stats. Maps use
// MapLibre (D9).

const message = (e: unknown) => (e instanceof Error ? e.message : 'Something went wrong.')
const pad = (n: number) => String(n).padStart(2, '0')
/** Minutes as hours:minutes, the way schedules print them (4:15). */
const hm = (m: number) => `${Math.floor(m / 60)}:${pad(Math.abs(m % 60))}`
/** The schedule's fleet code as people say it. */
const aircraftName = typeName
const monthName = (y: number, m: number) => new Date(Date.UTC(y, m - 1, 1)).toLocaleDateString(undefined, { month: 'long', year: 'numeric', timeZone: 'UTC' })
const dayRange = (first: string, last: string) => (first === last ? shortDay(first) : `${shortDay(first)} – ${shortDay(last)}`)
function countdown(min: number) {
  if (min < 60) return `in ${Math.max(1, min)} min`
  if (min < 24 * 60) return `in ${Math.floor(min / 60)} h ${min % 60 ? `${min % 60} min` : ''}`.trim()
  const d = Math.floor(min / 1440)
  const h = Math.floor((min % 1440) / 60)
  return `in ${d} ${d === 1 ? 'day' : 'days'}${h ? ` ${h} h` : ''}`
}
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
  const [error, setError] = useState<string | null>(null)
  const fail = useFail(onSignedOut, setError)
  const load = useCallback(() => {
    flightsApi.next().then(setNext).catch(() => undefined)
    return flightsApi.home().then(setHome).catch(fail)
  }, [fail])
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
        <Card>
          <div className="p-5 text-sm">
            <p className="font-semibold">Your trips show here once you upload a schedule.</p>
            <p className="mt-1 text-ink-soft">The detailed text export gives the most: tails, hotels and who you're flying with.</p>
            <a href="#/flights/schedule" className="mt-3 inline-block text-sm font-semibold text-accent">
              Upload a schedule
            </a>
          </div>
        </Card>
      )}
      {home?.hasSchedule && next?.leg && (
        <NextFlightCard
          next={next}
          commute={
            // The train, on the next flight when it's the next trip's first (L10).
            home.commute?.out && !home.now && home.next && next.leg.date === home.next.firstDay && next.leg.origin === home.commute.airport ? home.commute : null
          }
        />
      )}
      {home?.now && (
        <Card title="Flying now">
          <a href={tripHref(home.now)} className="block px-5 pt-4 pb-2">
            <span className="flex items-center justify-between gap-3">
              <span className="font-semibold">Trip {home.now.code}</span>
              <span className="text-xs text-ink-soft">{dayRange(home.now.firstDay, home.now.lastDay)}</span>
            </span>
          </a>
          {home.today ? (
            <>
              <p className="px-5 text-xs text-ink-soft">
                Today: report {home.today.report} · release {home.today.release}
              </p>
              <Rows>
                {home.today.legs.map((l, i, all) => (
                  <LegRow key={l.seq} leg={l} last={i === all.length - 1 && !home.today!.overnight} />
                ))}
                {home.today.overnight && <OvernightRow night={home.today.overnight} />}
              </Rows>
            </>
          ) : (
            <p className="px-5 pb-4 text-xs text-ink-soft">No flights today.</p>
          )}
        </Card>
      )}
      {home?.next && (
        <Card title="Next trip">
          <a href={tripHref(home.next)} className="flex items-start gap-3 p-5">
            <span className="w-7 shrink-0">{icons.plane}</span>
            <span className="min-w-0 flex-1">
              <span className="block font-semibold">
                Trip {home.next.code} · {dayRange(home.next.firstDay, home.next.lastDay)}
              </span>
              <span className="mt-0.5 block text-sm">
                Report {home.next.report.slice(11, 16)}
                {home.minutesToReport != null && <span className="text-ink-soft"> · {countdown(home.minutesToReport)}</span>}
              </span>
              {home.commute?.out ? (
                <CommuteLine plan={home.commute} className="mt-0.5" />
              ) : home.leaveBy ? (
                <span className="mt-0.5 block text-sm font-semibold text-gold-ink">Leave by {home.leaveBy}</span>
              ) : null}
              {home.next.overnights.length > 0 && <span className="mt-1 block truncate text-xs text-ink-soft">Overnights: {home.next.overnights.join(' · ')}</span>}
            </span>
          </a>
          {home.leaveMinutes == null && !home.commute && (
            <p className="px-5 pb-4 text-xs text-ink-soft">
              <a href="#/flights/settings" className="font-semibold text-accent">
                Set when you leave home
              </a>{' '}
              to see "Leave by" here.
            </p>
          )}
        </Card>
      )}
      {home && (
        <Card>
          <Rows>
            <Row icon={icons.plane} label="Trips" hint="Each trip's days, flights, crew and pay" href="#/flights/trips" />
            <Row icon={icons.hotel} label="Overnights" hint={home.overnights ? `${home.overnights} ${home.overnights === 1 ? 'place' : 'places'} you stay` : 'Hotels and places you like'} href="#/flights/overnights" />
            <Row icon={icons.stats} label="Stats" hint="Hours, miles, airports and more" href="#/flights/stats" />
            <Row icon={icons.days} label="Schedule" hint="Import a month and edit past schedules" href="#/flights/schedule" />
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
      <PageHeader title="Flights settings" back={FLIGHTS_BACK} />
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
          <p id="leave-help" className="mt-2 text-xs text-ink-soft">
            Your next trip shows "Leave by", that long before report. Leave it empty to hide it. With a train station picked below, the train decides instead.
          </p>
          <Button type="submit" disabled={busy} className="mt-4 w-full">
            {busy ? 'Saving…' : 'Save'}
          </Button>
          {saved && <p className="mt-2 text-center text-xs font-semibold text-good">Saved</p>}
        </form>
      )}
      <CommuteSettingsCard onError={fail} />
      <LiveSettingsCard onSignedOut={onSignedOut} />
      <ServiceSettingsCard onError={fail} />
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

function TripsScreen({ onSignedOut }: { onSignedOut: () => void }) {
  const [months, setMonths] = useState<TripMonth[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const fail = useFail(onSignedOut, setError)
  const load = useCallback(() => flightsApi.trips().then(setMonths).catch(fail), [fail])
  useEffect(() => {
    void load()
  }, [load])
  useResume(load)

  return (
    <Page>
      <PageHeader
        title="Trips"
        back={FLIGHTS_BACK}
        action={
          <a href="#/flights/crew" className="neu-sm shrink-0 rounded-full px-3.5 py-1.5 text-xs font-semibold text-accent">
            Crew
          </a>
        }
      />
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      {!months && !error && <Loading label="Loading trips" shape="list" />}
      {months?.length === 0 && (
        <Card>
          <p className="p-5 text-sm text-ink-soft">
            No trips yet.{' '}
            <a href="#/flights/schedule" className="font-semibold text-accent">
              Upload a schedule
            </a>{' '}
            to see them here.
          </p>
        </Card>
      )}
      {months?.map((m) => (
        <Card key={`${m.year}-${m.month}`} title={monthName(m.year, m.month)}>
          <Rows>
            {m.trips.map((t) => (
              <Row
                key={t.key}
                icon={icons.plane}
                label={
                  <span className="flex items-center gap-2">
                    <span className={`font-semibold ${t.dropped ? 'line-through opacity-60' : ''}`}>{t.code}</span>
                    <StatusPill trip={t} />
                  </span>
                }
                hint={`${dayRange(t.firstDay, t.lastDay)} · ${t.legs} ${t.legs === 1 ? 'flight' : 'flights'}${t.overnights.length ? ` · ${t.overnights.join(' · ')}` : ''}`}
                value={<span className="text-xs">{hm(t.creditMinutes)}</span>}
                href={tripHref(t)}
              />
            ))}
          </Rows>
        </Card>
      ))}
    </Page>
  )
}

/**
 * One flight. Its turn (the time on the ground before the next flight) sits centered on the line under it, between the two
 * flights it separates (DECISIONS.md 405); not under the last row, where there's no line.
 */
function LegRow({ leg, highlight = false, last = false }: { leg: FlightLeg; highlight?: boolean; last?: boolean }) {
  const type = aircraftName(leg.aircraft)
  const f = leg.flown
  const tail = f?.tail ?? leg.tail
  return (
    <li className={`relative flex items-start gap-3 px-5 py-3 text-sm ${highlight ? 'bg-gold/10' : ''}`}>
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
      {leg.turnMinutes != null && !last && (
        <span className="absolute bottom-0 left-1/2 z-10 -translate-x-1/2 translate-y-1/2 whitespace-nowrap rounded-full bg-surface px-2.5 py-0.5 text-[11px] tabular-nums text-ink-soft ring-1 ring-ink/[0.07]">
          Turn {hm(leg.turnMinutes)}
        </span>
      )}
    </li>
  )
}

function OvernightRow({ night }: { night: { id: string; airport: string; city: string | null; hotel: string | null; layoverMinutes: number | null } }) {
  return (
    <Row
      icon={icons.hotel}
      label={
        <span>
          Overnight · <span className="font-semibold">{night.city ? `${night.city} (${night.airport})` : night.airport}</span>
        </span>
      }
      hint={`${night.hotel ?? 'Hotel not listed yet'}${night.layoverMinutes ? ` · ${hm(night.layoverMinutes)} layover` : ''}`}
      href={`#/flights/overnight/${night.id}`}
    />
  )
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

  if (!trip)
    return (
      <Page>
        <PageHeader title="Trip" back={{ href: '#/flights/trips', label: 'Trips' }} />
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
      return from && to && l.origin !== l.destination ? [{ from, to, highlight: t.status === 'now' && d.date === today }] : []
    }),
  )
  const pins: MapPin[] = trip.airports.flatMap((a) => {
    const s = spotOf(a)
    return s ? [{ at: s, label: a.code, kind: 'airport' as const, title: a.city ? `${a.code}, ${a.city}` : a.code }] : []
  })
  const missing = trip.airports.filter((a) => !spotOf(a)).map((a) => a.code)
  const p = trip.pay

  return (
    <Page>
      <PageHeader title={`Trip ${t.code}`} sub={`${dayRange(t.firstDay, t.lastDay)} · ${t.days} ${t.days === 1 ? 'day' : 'days'}`} back={{ href: '#/flights/trips', label: 'Trips' }} />
      {t.dropped && (
        <p className="mt-3 rounded-2xl bg-ink/[0.06] px-4 py-3 text-xs text-ink-soft">You dropped this trip, so it's left out of your pay and everywhere else.</p>
      )}
      <div className="mt-5">
        <FlightsMap lines={lines} pins={pins} height={220} label={`Map of trip ${t.code}`} />
        {missing.length > 0 && <p className="mt-1.5 px-2 text-[11px] text-ink-soft">Not on the map: {missing.join(', ')}</p>}
      </div>

      <section className="mt-5 grid grid-cols-4 gap-2 text-center">
        <Tile label="Credit" value={hm(t.creditMinutes)} />
        {/* Pay after taxes in place of block (DECISIONS.md 405), when the trip has pay. */}
        {p ? <Tile label="Pay" value={wholeDollars(p.afterTaxCents)} /> : <Tile label="Block" value={hm(trip.blockMinutes)} />}
        <Tile label="Away" value={hm(trip.tafbMinutes)} />
        <Tile label="Flights" value={String(t.legs)} />
      </section>

      {t.status !== 'done' && !t.dropped && <CommuteCard year={t.year} month={t.month} tripKey={t.key} />}

      {trip.days.map((d) => (
        <TripDayCard key={d.date} day={d} isToday={d.date === today} />
      ))}

      {trip.crew.length > 0 && (
        <Card
          title={t.status === 'upcoming' ? "Who you're flying with" : 'Who you flew with'}
          action={
            t.status !== 'upcoming' ? (
              <a href={reviewHref(t)} className="text-xs font-semibold text-accent">
                {trip.crew.every((c) => c.review) ? 'Your reviews' : 'Review your crew'}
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
          <p className="px-5 pb-4 text-[11px] text-ink-soft">Only you can see these names and your notes. They're never shared.</p>
        </Card>
      )}

      {p && (
        <Card title="Pay for this trip">
          <Rows>
            <Row label="Credit" hint={hm(t.creditMinutes)} value={formatCents(p.creditCents)} />
            {p.overtimeCents > 0 && <Row label="Overtime" value={formatCents(p.overtimeCents)} />}
            <Row label="Boarding pay" value={formatCents(p.boardingCents)} />
            <Row label="Per diem" hint={`${hm(p.tafbMinutes)} away at ${formatCents(p.perDiemCentsPerHour)} an hour`} value={formatCents(p.perDiemCents)} />
            <Row label={<span className="font-semibold">Total, before taxes</span>} value={formatCents(p.totalCents)} />
            <Row
              label={<span className="font-semibold">After taxes</span>}
              hint={
                p.flatNetPercent != null
                  ? `A flat ${p.flatNetPercent}% until you add pay stubs`
                  : `About ${formatCents(p.totalCents - p.afterTaxCents)} in taxes`
              }
              value={formatCents(p.afterTaxCents)}
            />
          </Rows>
        </Card>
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
    <div className="neu rounded-2xl px-2 py-3">
      <span className="block text-base font-bold tabular-nums">{value}</span>
      <span className="block text-[11px] text-ink-soft">{label}</span>
      {sub && <span className="block text-[10px] text-ink-soft">{sub}</span>}
    </div>
  )
}

function TripDayCard({ day, isToday }: { day: TripDay; isToday: boolean }) {
  return (
    <Card title={`${isToday ? 'Today · ' : ''}${new Date(day.date + 'T00:00:00').toLocaleDateString(undefined, { weekday: 'long', month: 'short', day: 'numeric' })}`}>
      <p className="px-5 pt-4 text-xs text-ink-soft">
        Report <span className="font-semibold text-ink">{day.report}</span> · Release <span className="font-semibold text-ink">{day.release}</span> · Duty {hm(day.dutyMinutes)} · Credit{' '}
        {hm(day.creditMinutes)}
      </p>
      <Rows>
        {day.legs.map((l, i, all) => (
          <LegRow key={l.seq} leg={l} last={i === all.length - 1 && !day.overnight} />
        ))}
        {day.overnight && <OvernightRow night={day.overnight} />}
      </Rows>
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
      <PageHeader title="Crew" sub="Who you've flown with" back={{ href: '#/flights/trips', label: 'Trips' }} />
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      {!crew && !error && <Loading label="Loading crew" shape="list" />}
      {crew?.length === 0 && (
        <Card>
          <p className="p-5 text-sm text-ink-soft">Names show here from your schedule's crew list. The detailed text export has it.</p>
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
          <p className="px-5 pb-4 text-[11px] text-ink-soft">Only names, never employee numbers. Only you can see them, and your notes.</p>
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
        <Card title="Trips together">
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
          <p className="mt-1 text-xs text-ink-soft">If a name is spelled two ways, merge them: their trips and notes come here, and later schedules match both.</p>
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
        title="Review your crew"
        sub={page ? `Trip ${page.trip.code} · ${dayRange(page.trip.firstDay, page.trip.lastDay)}` : undefined}
        back={{ href: tripHref(trip), label: page ? `Trip ${page.trip.code}` : 'Trip' }}
      />
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      {!page && !error && <Loading label="Loading the crew" />}
      {page && page.people.length === 0 && (
        <Card>
          <p className="p-5 text-sm text-ink-soft">This trip has no crew list. The detailed text export has it.</p>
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
      <PageHeader title="Overnights" back={FLIGHTS_BACK} />
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      {!list && !error && <Loading label="Loading overnights" shape="list" />}
      {list?.length === 0 && (
        <Card>
          <p className="p-5 text-sm text-ink-soft">Each city and hotel you stay at gets a page here, kept from trip to trip, once your schedule has overnights.</p>
        </Card>
      )}
      {coming.length > 0 && <Card title="Coming up">{rows(coming)}</Card>}
      {past.length > 0 && <Card title="Where you've stayed">{rows(past)}</Card>}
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
        <PageHeader title="Overnight" back={{ href: '#/flights/overnights', label: 'Overnights' }} />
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
      <PageHeader title={o.city ? `${o.city}` : o.airport} sub={`${o.airport} · ${o.hotel ?? 'Hotel not listed yet'}`} back={{ href: '#/flights/overnights', label: 'Overnights' }} />
      {error && <ErrorNotice message={error} />}

      <div className="mt-5">
        <FlightsMap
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
            {pinning ? 'Tap the map where the hotel is' : hotelSpot ? 'Move the hotel pin' : 'Pin the hotel'}
          </button>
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
                {o.notes || o.shuttlePhone ? 'Edit notes' : 'Add the shuttle phone or notes'}
              </button>
            </div>
          )}
        </div>
      </Card>

      <Card
        title="Places"
        action={
          <button type="button" className="text-xs font-semibold text-accent" onClick={() => setEditing('new')}>
            Add a place
          </button>
        }
      >
        {o.places.length === 0 ? (
          <p className="p-5 text-sm text-ink-soft">Food, coffee, a gym, a walk: save what you liked, and it's here next time.</p>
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
        <Card title="Your nights here">
          <Rows>
            {o.stays.map((s) => (
              <Row key={`${s.night}-${s.key}`} label={shortDay(s.night)} hint={`Trip ${s.code}${s.layoverMinutes ? ` · ${hm(s.layoverMinutes)} layover` : ''}`} href={tripHref(s)} />
            ))}
          </Rows>
        </Card>
      )}

      {o.otherHotels.length > 0 && (
        <Card title={`Other hotels in ${near}`}>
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
      <form className={sheetCls} onClick={(e) => e.stopPropagation()} onSubmit={submit} aria-label={place ? 'Edit place' : 'Add a place'}>
        <h2 className="text-lg font-bold">{place ? 'Edit place' : 'Add a place'}</h2>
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
  { value: 'month', label: 'This month' },
  { value: 'year', label: 'This year' },
  { value: '12m', label: '12 months' },
  { value: 'all', label: 'All time' },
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
      <div className="mt-4">
        <Chips options={RANGES} value={range} onChange={pick} label="Time range" />
      </div>
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      {!s && !error && <Loading label="Working out your stats" />}
      {s && s.flights + s.deadheads === 0 && (
        <Card>
          <p className="p-5 text-sm text-ink-soft">Nothing flown in this range yet. Stats count flights once they've landed. Upload older schedule months to fill in your history.</p>
        </Card>
      )}
      {s && s.flights + s.deadheads > 0 && (
        <>
          <section className="mt-5 grid grid-cols-3 gap-2 text-center" aria-label="Totals">
            <Tile label="Flights" value={String(s.flights)} sub={s.deadheads ? `+ ${s.deadheads} deadhead` : undefined} />
            <Tile label="Block hours" value={hm(s.blockMinutes)} />
            <Tile label="Credit" value={hm(s.creditMinutes)} />
            <Tile label="Duty days" value={String(s.dutyDays)} />
            <Tile label="Days away" value={String(s.daysAway)} />
            <Tile label="Miles" value={s.miles.toLocaleString()} />
          </section>

          <Card title="Everywhere you've been">
            <div className="p-2">
              <FlightsMap pins={pins} lines={lines} height={260} label="Map of the airports you've flown to, sized by visits, with your routes" />
            </div>
          </Card>

          <Card title="Records">
            <Rows>
              {s.longest && <Row label="Longest flight" hint={`${s.longest.flight} · ${shortDay(s.longest.date)}`} value={`${s.longest.origin}–${s.longest.destination} · ${s.longest.miles} mi`} />}
              {s.shortest && <Row label="Shortest flight" hint={`${s.shortest.flight} · ${shortDay(s.shortest.date)}`} value={`${s.shortest.origin}–${s.shortest.destination} · ${s.shortest.miles} mi`} />}
              {s.longestDuty && <Row label="Longest duty day" hint={`Trip ${s.longestDuty.code} · ${shortDay(s.longestDuty.date)}`} value={hm(s.longestDuty.dutyMinutes)} />}
            </Rows>
          </Card>

          <StatList title="Airports" items={s.airports.slice(0, 10).map((a) => ({ label: `${a.code}${a.city ? ` · ${a.city}` : ''}`, hint: a.first === a.last ? shortDay(a.first) : `${shortDay(a.first)} to ${shortDay(a.last)}`, value: `${a.visits}×` }))} />
          <StatList title="Where you overnight" items={s.overnightCities.map((c) => ({ label: c.label, value: `${c.count} ${c.count === 1 ? 'night' : 'nights'}` }))} />
          <StatList title="Hotels" items={s.overnightHotels.map((c) => ({ label: c.label, value: `${c.count} ${c.count === 1 ? 'night' : 'nights'}` }))} />
          <StatList title="Routes you fly most" items={s.routes.map((r) => ({ label: `${r.from} – ${r.to}`, hint: r.miles ? `${r.miles} mi` : undefined, value: `${r.times}×` }))} />
          <StatList title="Aircraft" items={s.aircraft.map((c) => ({ label: aircraftName(c.label) ?? c.label, value: `${c.count} ${c.count === 1 ? 'flight' : 'flights'}` }))} />
          <StatList title="Tails you've flown most" items={s.tails.map((c) => ({ label: c.label, value: `${c.count}×` }))} note="From the schedule's planned tails." />

          {s.months.length > 0 && (
            <Card title="By month">
              <div className="overflow-x-auto px-3 py-3">
                <table className="w-full text-right text-xs tabular-nums">
                  <thead className="text-ink-soft">
                    <tr>
                      <th className="px-2 py-1 text-left font-semibold">Month</th>
                      <th className="px-2 py-1 font-semibold">Flights</th>
                      <th className="px-2 py-1 font-semibold">Block</th>
                      <th className="px-2 py-1 font-semibold">Credit</th>
                      <th className="px-2 py-1 font-semibold">Duty days</th>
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
            </Card>
          )}

          <StatList title="Crew you've flown with most" items={s.crew.map((c) => ({ label: c.label, value: `${c.count} ${c.count === 1 ? 'trip' : 'trips'}` }))} note="Only you can see this." />
          <p className="mt-4 px-2 text-[11px] text-ink-soft">On-time numbers come once Flights has live flight data.</p>
        </>
      )}
    </Page>
  )
}

function StatList({ title, items, note }: { title: string; items: { label: string; hint?: string; value: ReactNode }[]; note?: string }) {
  if (items.length === 0) return null
  return (
    <Card title={title}>
      <Rows>
        {items.map((i) => (
          <Row key={i.label} label={i.label} hint={i.hint} value={<span className="text-xs">{i.value}</span>} />
        ))}
      </Rows>
      {note && <p className="px-5 pb-4 text-[11px] text-ink-soft">{note}</p>}
    </Card>
  )
}
