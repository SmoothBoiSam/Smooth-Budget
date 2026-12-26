import { PinHereButton } from './PinHere'
import { StarPicker } from './HotelDetails'
import { rateHotel } from './hotelInput'
import { useEffect, useState, type FormEvent, type ReactNode } from 'react'
import { flightsApi, tripHref, type Briefing, type FriendNow, type LegLive, type NextFlight, type NowCards, type NowInfo, type NowNight, type PlanePosition, type RideProfile, type Timing, type TripStep } from './api'
import { typeName } from './aircraft'
import { CommuteBody } from './Commute'
import { shortDay } from './days'
import { flightCode } from './flightCode'
import FlightsMap, { type MapPin, type Spot } from './FlightsMap'
import { formatCents } from './format'
import { clock, countdown, friendKey, liveFlight, STEP, untilText, useNow, usePlanePosition, type LiveFlight } from './legPhases'
import { FlightSides } from './NextFlight'
import { saved, useOnline } from './offline'
import { fieldCls } from './pets'
import { Button, Card, Loading, SectionTitle } from './ui'

// The Now section at the top of Flights (DECISIONS.md 465): one card for each trip or flight happening now. Your trip first
// (its title, dates and aircraft, a progress line from left to right, then the step you're on: the commute, a flight, an
// overnight or the trip's summary), then your own flights, your friends' trips and flights, and the flights you track.

const MIN = 60_000
const pad = (n: number) => String(n).padStart(2, '0')
const hm = (m: number) => `${Math.floor(m / 60)}:${pad(Math.abs(m % 60))}`
const spotOf = (a: { lat: number | null; lon: number | null } | null): Spot | null => (a && a.lat != null && a.lon != null ? { lat: a.lat, lon: a.lon } : null)
/** Boarding by carrier when nothing is saved yet: United Express boards 25 minutes out (L13). */
const FALLBACK: Timing = { boarding: 25, taxiOut: 15, climb: 20, descent: 25, taxiIn: 8 }
/** "Dec 20" */
const monthDay = (iso: string) => new Date(`${iso.slice(0, 10)}T12:00:00`).toLocaleDateString('en-US', { month: 'short', day: 'numeric' })
/** "Dec 20 - Dec 24", or one day. */
const days = (first: string, last: string) => (first === last ? monthDay(first) : `${monthDay(first)} - ${monthDay(last)}`)
const typeOf = (code: string | null | undefined) => (code ? (typeName(code) ?? code) : null)

function inText(min: number) {
  if (min <= 0) return 'now'
  if (min < 60) return `in ${min} min`
  if (min < 24 * 60) return `in ${Math.floor(min / 60)} h${min % 60 ? ` ${min % 60} min` : ''}`
  const d = Math.floor(min / 1440)
  return `in ${d} ${d === 1 ? 'day' : 'days'}`
}

/** The next working flight after a deadhead, for the connection line. */
function connection(next: NextFlight, l: LegLive) {
  return next.later.find((x) => x.date === l.date && !x.deadhead && !x.cancelled && x.departureUtc > l.arrivalUtc) ?? null
}

function Connection({ next, l }: { next: NextFlight; l: LegLive }) {
  const c = connection(next, l)
  if (!c) return null
  const lands = Date.parse(l.times.in)
  const leaves = Date.parse(c.times.out)
  const spare = Math.round((leaves - lands) / MIN)
  return (
    <p className="mt-3 rounded-2xl bg-ink/[0.04] px-3 py-2 text-xs">
      <span className="text-ink-soft">Your connection: </span>
      <span className="font-semibold">
        {flightCode(c.flight, c.carrier)} to {c.destination} at {clock(leaves)}
      </span>
      {c.gate ? <span> · gate {c.gate}</span> : null}
      <span className={spare < 30 ? 'font-semibold text-danger' : 'text-ink-soft'}> · {spare} min after you land{l.arrivalGate ? ` at ${l.arrivalGate}` : ''}</span>
    </p>
  )
}

function Countdown({ label, at, now }: { label: string; at: number; now: number }) {
  return (
    <span className="block">
      <span className="text-xs text-ink-soft">{label}</span>
      <span className="block text-2xl font-bold tabular-nums">{untilText(at - now)}</span>
      <span className="block text-xs text-ink-soft">at {clock(at)}</span>
    </span>
  )
}


/** A time on this phone's clock as "HH:mm", for the van input. */
const localHm = (iso: string) => {
  const d = new Date(iso)
  return `${pad(d.getHours())}:${pad(d.getMinutes())}`
}

/** The overnight (L13): the van, asked after you land; the hotel on the map; what it has, your rating and notes. */
function LayoverCard({ night, now, onChanged, onError }: { night: NowNight; now: number; onChanged: () => void; onError: (e: unknown) => void }) {
  const [editing, setEditing] = useState(!night.vanUtc)
  const [value, setValue] = useState(localHm(night.vanUtc ?? night.suggestedVanUtc))
  const [rating, setRating] = useState(night.rating)
  const [busy, setBusy] = useState(false)
  const [problem, setProblem] = useState<string | null>(null)

  async function save(e: FormEvent) {
    e.preventDefault()
    // The time as typed on this phone, on the day it falls before the report: tonight, or tomorrow morning.
    const [h, m] = value.split(':').map(Number)
    const report = new Date(night.reportUtc)
    const van = new Date(report)
    van.setHours(h, m, 0, 0)
    if (van > report) van.setDate(van.getDate() - 1)
    setBusy(true)
    setProblem(null)
    try {
      await flightsApi.saveVan(night.night, van.toISOString())
      setEditing(false)
      onChanged()
    } catch (err) {
      if (err instanceof Error) setProblem(err.message)
      onError(err)
    } finally {
      setBusy(false)
    }
  }
  async function rate(n: number | null) {
    const before = rating
    setRating(n)
    try {
      await rateHotel(night.overnightId, n)
    } catch (err) {
      setRating(before)
      onError(err)
    }
  }

  const hotel = spotOf(night)
  const airport = spotOf(night.where)
  const pins: MapPin[] = hotel ? [{ at: hotel, label: night.hotel ?? 'Hotel', kind: 'hotel' }] : airport ? [{ at: airport, label: night.airport, kind: 'airport' }] : []
  const van = night.vanUtc ? Date.parse(night.vanUtc) : null
  return (
    <section>
      <p className="px-1 text-lg font-bold">Overnight · {night.city ?? night.airport}</p>
      <div className="mt-1 px-1">
        {editing ? (
          <form onSubmit={(e) => void save(e)}>
            <label className="block text-sm font-semibold" htmlFor="van-time">
              When's your van?
            </label>
            <p className="mt-0.5 text-xs text-ink-soft">
              {night.suggestedFromLastStay ? 'From your last stay here.' : 'The front desk tells you at check-in.'}
            </p>
            <div className="mt-2 flex items-center gap-2">
              <input id="van-time" type="time" required value={value} onChange={(e) => setValue(e.target.value)} className={`${fieldCls} w-32`} />
              <Button type="submit" disabled={busy}>
                Save
              </Button>
              {night.vanUtc && (
                <button type="button" className="text-sm font-semibold text-accent" onClick={() => setEditing(false)}>
                  Cancel
                </button>
              )}
            </div>
            {problem && <p className="mt-1 text-xs text-danger">{problem}</p>}
            {/* At the hotel with the van time: pin it where you are, in one tap (DECISIONS.md 455). */}
            {!hotel && (
              <div className="mt-3 flex flex-wrap items-center gap-2">
                <PinHereButton overnightId={night.overnightId} onPinned={onChanged} />
              </div>
            )}
          </form>
        ) : van ? (
          <div className="flex items-start justify-between gap-3">
            <Countdown label="Van" at={van} now={now} />
            <button type="button" className="text-sm font-semibold text-accent" onClick={() => setEditing(true)}>
              Change
            </button>
          </div>
        ) : null}
        <p className="mt-3 text-sm">
          Report {night.report} <span className="text-ink-soft">({shortDay(night.reportUtc.slice(0, 10))})</span>
        </p>
      </div>
      {pins.length > 0 && (
        <div className="mt-3">
          <FlightsMap pins={pins} bleed height={220} label={`Map of ${night.hotel ?? night.airport}`} />
        </div>
      )}
      <div className="mt-3 px-1">
        <a href={`#/flights/overnight/${night.overnightId}`} className="block font-semibold">
          {night.hotel ?? 'Hotel not listed yet'}
        </a>
        <div className="mt-1">
          <StarPicker value={rating} onPick={(n) => void rate(n)} />
        </div>
        {night.amenities.length > 0 && (
          <p className="mt-2 flex flex-wrap gap-1.5">
            {night.amenities.map((a) => (
              <span key={a} className="rounded-full bg-ink/[0.06] px-2.5 py-0.5 text-xs">
                {a}
              </span>
            ))}
          </p>
        )}
        {night.hotelPhone && (
          <p className="mt-2 text-sm">
            Hotel{' '}
            <a href={`tel:${night.hotelPhone.replace(/[^\d+]/g, '')}`} className="font-semibold text-accent">
              {night.hotelPhone}
            </a>
          </p>
        )}
        {night.shuttleBy === 'hotel' && <p className="mt-1 text-sm">Shuttle · run by the hotel</p>}
        {night.shuttleBy === 'third' && (
          <p className="mt-1 text-sm">
            Shuttle{night.shuttleName ? ` · ${night.shuttleName}` : ''}{' '}
            {night.shuttlePhone && (
              <a href={`tel:${night.shuttlePhone.replace(/[^\d+]/g, '')}`} className="font-semibold text-accent">
                {night.shuttlePhone}
              </a>
            )}
          </p>
        )}
        {night.notes && <p className="mt-2 whitespace-pre-line text-sm text-ink-soft">{night.notes}</p>}
        <a href={`#/flights/overnight/${night.overnightId}`} className="mt-2 inline-block text-sm font-semibold text-accent">
          Edit the Hotel
        </a>
      </div>
    </section>
  )
}

function Tile({ label, value }: { label: string; value: ReactNode }) {
  return (
    <span className="block rounded-2xl bg-ink/[0.04] px-3 py-2">
      <span className="block text-[11px] text-ink-soft">{label}</span>
      <span className="block font-semibold tabular-nums">{value}</span>
    </span>
  )
}

/** The trip's summary (L13): the train home and what the trip came to. */
function DoneBody({ now: n }: { now: NowInfo }) {
  const d = n.done
  const h = n.commute?.home
  return (
    <div>
      <p className="mb-3 text-lg font-bold">Trip Done</p>
      {h && n.commute && (
        <p className="mb-3 text-sm">
          Take the <b>{h.train.departs}</b> {h.train.route} home from {n.commute.airport}
          {h.train.status ? <span className={`font-semibold ${h.train.status === 'On time' ? 'text-good' : 'text-gold-ink'}`}> · {h.train.status}</span> : null}
        </p>
      )}
      {d && (
        <span className="grid grid-cols-3 gap-2">
          {d.afterTaxCents != null && <Tile label="After taxes" value={formatCents(d.afterTaxCents)} />}
          <Tile label="Flights" value={d.flights} />
          <Tile label="Credit" value={hm(d.creditMinutes)} />
          <Tile label="Block" value={hm(d.blockMinutes)} />
          <Tile label="Away" value={hm(d.tafbMinutes)} />
          <Tile label="Nights" value={d.nights} />
        </span>
      )}
      {d?.flatNetPercent != null && <p className="mt-2 text-xs text-ink-soft">About {d.flatNetPercent}% after taxes until you add pay stubs.</p>}
    </div>
  )
}

// ---------------------------------------------------------------- the progress line, left to right

const KIND_SIZE = { big: 26, small: 16 }

function StepIcon({ kind, size }: { kind: TripStep['kind']; size: number }) {
  if (kind === 'flight')
    return (
      <svg viewBox="0 0 24 24" width={size} height={size} aria-hidden>
        <path
          transform="rotate(90 12 12)"
          d="M12 2c.8 0 1.4.7 1.4 1.6v5.3l7.6 4.6v2l-7.6-2.4v4.6l2.2 1.7v1.6L12 20l-3.6 1v-1.6l2.2-1.7v-4.6L3 15.5v-2l7.6-4.6V3.6C10.6 2.7 11.2 2 12 2z"
          fill="currentColor"
        />
      </svg>
    )
  if (kind === 'overnight')
    return (
      <svg viewBox="0 0 24 24" width={size} height={size} aria-hidden fill="none" stroke="currentColor" strokeWidth={2.2} strokeLinecap="round" strokeLinejoin="round">
        <path d="M3 6v13M3 15h18v4M21 15v-3a3 3 0 0 0-3-3h-7v6" />
        <circle cx="7" cy="11.5" r="1.8" fill="currentColor" stroke="none" />
      </svg>
    )
  return (
    <svg viewBox="0 0 24 24" width={size} height={size} aria-hidden fill="none" stroke="currentColor" strokeWidth={2.2} strokeLinecap="round" strokeLinejoin="round">
      <rect x="5" y="3" width="14" height="14" rx="3" />
      <path d="M5 11h14M9 21l1.5-4M15 21l-1.5-4" />
      <circle cx="9" cy="14" r="0.6" fill="currentColor" />
      <circle cx="15" cy="14" r="0.6" fill="currentColor" />
    </svg>
  )
}

type LineItem = { step: TripStep; dot: boolean; done: boolean }

/** More than 16 steps don't fit across a phone: each finished day shrinks to one small dot (DECISIONS.md 465). */
function lineItems(steps: TripStep[]): LineItem[] {
  const all = steps.map((step) => ({ step, dot: false, done: step.done }))
  if (all.length <= 16) return all
  const out: LineItem[] = []
  let day: LineItem[] = []
  for (const x of all) {
    if (!x.done) {
      if (day.length) out.push({ step: day[day.length - 1].step, dot: true, done: true })
      day = []
      out.push(x)
      continue
    }
    day.push(x)
    if (x.step.kind === 'overnight') {
      out.push({ step: x.step, dot: true, done: true })
      day = []
    }
  }
  if (day.length) out.push({ step: day[day.length - 1].step, dot: true, done: true })
  return out
}

/**
 * The trip's progress line (DECISIONS.md 465): dotted from left to right, an icon at each step (a train for a commute, a plane
 * for a flight, a bed for an overnight). The step you're on is green and larger; behind it the line is solid green.
 */
function TripLine({ steps }: { steps: TripStep[] }) {
  const items = lineItems(steps)
  const at = items.findIndex((x) => !x.done)
  const current = at === -1 ? items.length - 1 : at
  const share = items.length > 1 ? (current / (items.length - 1)) * 100 : 0
  return (
    <div className="relative mt-4 h-8" role="img" aria-label={`Trip progress: ${items[current]?.step.label ?? ''}`}>
      <span aria-hidden className="absolute inset-x-2 top-1/2 border-t-2 border-dotted border-ink/25" />
      <span aria-hidden className="absolute left-2 top-1/2 h-0.5 -translate-y-px bg-good" style={{ width: `calc((100% - 1rem) * ${share / 100})` }} />
      <span className="absolute inset-x-0 top-0 flex h-8 items-center justify-between">
        {items.map((x, i) => {
          const now = i === current && at !== -1
          if (x.dot) return <span key={i} title={x.step.label} className="relative size-2 rounded-full bg-good" />
          const size = now ? KIND_SIZE.big : KIND_SIZE.small
          return (
            <span
              key={i}
              title={x.step.label}
              className={`relative flex items-center justify-center rounded-full ${now ? 'size-8 bg-good text-white' : x.done ? 'size-5 bg-surface text-good' : 'size-5 bg-surface text-ink-faint'}`}
            >
              <StepIcon kind={x.step.kind} size={now ? size - 8 : size - 2} />
            </span>
          )
        })}
      </span>
    </div>
  )
}

// ---------------------------------------------------------------- a flight, small

/** The briefing a card's flight needs (the ride, both airports, the timers): kept on the phone, asked again every 2 minutes. */
function useBriefing(id: string, friend?: string) {
  const key = friend ? friendKey(friend, id) : id
  const [b, setB] = useState<Briefing | null>(() => saved.briefing(key))
  useEffect(() => {
    const life = { gone: false }
    const get = () => {
      if (!navigator.onLine) return
      ;(friend ? flightsApi.friendBriefing(friend, id) : flightsApi.briefing(id))
        .then((x) => {
          if (life.gone) return
          saved.setBriefing(key, x)
          setB(x)
        })
        .catch(() => undefined)
    }
    const had = saved.briefing(key)
    if (!had || Date.now() - Date.parse(had.savedUtc) > 2 * MIN) get()
    const t = window.setInterval(() => document.visibilityState === 'visible' && get(), 2 * MIN)
    return () => {
      life.gone = true
      window.clearInterval(t)
    }
  }, [id, friend, key])
  return b
}

const RIDE_FILL: Record<string, string> = { smooth: 'var(--color-good)', light: 'var(--color-gold)', moderate: 'var(--color-danger)' }
const RIDE_NAME: Record<string, string> = { smooth: 'Smooth', light: 'Light', moderate: 'Moderate' }

/**
 * The ride, small (DECISIONS.md 465): the flight as a dotted line from takeoff to landing, no altitude; pilot reports as
 * dots along it, fading as they age; the turbulence forecasts as boxes over it; the plane moving along with its trail in
 * blue (lighter when its place is a guess).
 */
function MiniRide({ profile, from, to, along, done, estimated, now }: { profile: RideProfile; from: string; to: string; along: number | null; done: boolean; estimated: boolean; now: number }) {
  const W = 320
  const H = 34
  const P = 14
  const x = (a: number) => P + Math.max(0, Math.min(1, a)) * (W - 2 * P)
  const y = 14
  const flown = done ? 1 : along
  return (
    <div className="mt-4 border-t border-ink/10 pt-3">
      <p className="flex items-baseline justify-between text-[11px] font-semibold text-ink-soft">
        <span>Ride</span>
        <span style={{ color: RIDE_FILL[profile.rating] }}>{RIDE_NAME[profile.rating] ?? profile.rating}</span>
      </p>
      <svg viewBox={`0 0 ${W} ${H}`} className="mt-1 w-full" role="img" aria-label={`Ride: ${profile.why}`}>
        {profile.bands.map((b, i) => (
          <rect key={`b${i}`} x={x(b.from)} y={y - 7} width={Math.max(4, x(b.to) - x(b.from))} height={14} rx={3} style={{ fill: RIDE_FILL[b.rating], opacity: 0.28 }}>
            <title>{b.text}</title>
          </rect>
        ))}
        <line x1={x(0)} x2={x(1)} y1={y} y2={y} className="stroke-ink-faint" strokeWidth={2} strokeDasharray="2 5" strokeLinecap="round" />
        {flown != null && flown > 0 && <line x1={x(0)} x2={x(flown)} y1={y} y2={y} className="stroke-accent" strokeWidth={2.5} strokeLinecap="round" />}
        {profile.points.map((p, i) => {
          const age = p.seenUtc ? (now - Date.parse(p.seenUtc)) / MIN : null
          return (
            <circle key={`p${i}`} cx={x(p.along)} cy={y} r={3.5} style={{ fill: RIDE_FILL[p.rating], opacity: age == null ? 1 : Math.max(0.2, 1 - (0.8 * age) / 90) }}>
              <title>{p.text}</title>
            </circle>
          )
        })}
        {along != null && !done && (
          <g transform={`translate(${x(along)} ${y}) rotate(90) scale(0.8) translate(-12 -12)`} opacity={estimated ? 0.5 : 1}>
            <path
              d="M12 2c.8 0 1.4.7 1.4 1.6v5.3l7.6 4.6v2l-7.6-2.4v4.6l2.2 1.7v1.6L12 20l-3.6 1v-1.6l2.2-1.7v-4.6L3 15.5v-2l7.6-4.6V3.6C10.6 2.7 11.2 2 12 2z"
              className="fill-accent stroke-surface"
              strokeWidth={1.5}
            />
          </g>
        )}
        <text x={x(0)} y={H - 1} className="fill-ink-soft text-[9px]">
          {from}
        </text>
        <text x={x(1)} y={H - 1} textAnchor="end" className="fill-ink-soft text-[9px]">
          {to}
        </text>
      </svg>
    </div>
  )
}

function MiniAircraft({ l }: { l: LegLive }) {
  return (
    <div className="mt-4 border-t border-ink/10 pt-3">
      <p className="text-[11px] font-semibold text-ink-soft">Aircraft</p>
      <p className="text-lg font-bold tracking-wide">{l.tail ?? 'Tail not known yet'}</p>
      <p className="text-xs text-ink-soft">
        {l.tailSource === 'live' ? 'Assigned' : l.tailSource === 'yours' ? 'Yours' : 'Planned'}
        {typeOf(l.aircraft) ? ` · ${typeOf(l.aircraft)}` : ''}
        {l.tailFrom && <span className="font-semibold text-gold-ink"> · Changed from {l.tailFrom}</span>}
      </p>
    </div>
  )
}

function MiniPhase({ f, now, cancelled }: { f: LiveFlight; now: number; cancelled: boolean }) {
  const title = cancelled ? 'Cancelled' : f.step === 'before' ? 'Before boarding' : f.step === 'done' ? 'At the gate' : STEP[f.step].title
  return (
    <div className="mt-4 flex items-start justify-between gap-4 border-t border-ink/10 pt-3">
      <span className="min-w-0">
        <span className="block text-[11px] font-semibold text-ink-soft">Flight Phase</span>
        <span className={`block text-lg font-bold leading-tight ${cancelled ? 'text-danger' : ''}`}>{title}</span>
      </span>
      {!cancelled && f.next && (
        <span className="shrink-0 text-right">
          <span className="block text-[11px] text-ink-soft">{f.next.title}</span>
          <span className="block text-lg font-bold tabular-nums leading-tight">{countdown(f.next.at - now)}</span>
        </span>
      )}
    </div>
  )
}

/**
 * A flight, small (DECISIONS.md 465): its number, both airports with their gates and times, the plane, the phase and the
 * ride. A tap opens its whole page. A friend's opens read-only.
 */
function MiniFlight({ leg, friend, now, next, title = true }: { leg: LegLive; friend?: string; now: number; next?: NextFlight | null; title?: boolean }) {
  const b = useBriefing(leg.id, friend)
  const online = useOnline()
  const key = friend ? friendKey(friend, leg.id) : leg.id
  const moving = !leg.cancelled && leg.phase !== 'before' && leg.phase !== 'in'
  const pos: PlanePosition | null = usePlanePosition(key, moving)
  // Offline: the clock moves the flight on from the last update (DECISIONS.md 465).
  const f = liveFlight(leg, b?.timing ?? FALLBACK, pos, now, b?.profile?.cruiseFeet, !online)
  const href = friend ? `#/flights/friendleg/${friend}/${leg.id}` : `#/flights/leg/${leg.id}`
  return (
    <a href={href} className="block">
      {title && <p className="text-center text-lg font-bold">Flight {flightCode(leg.flight, leg.carrier)}</p>}
      <div className={title ? 'mt-3' : ''}>
        <FlightSides l={leg} data={{ from: b?.flight.from ?? null, to: b?.flight.to ?? null }} />
      </div>
      <MiniAircraft l={leg} />
      <MiniPhase f={f} now={now} cancelled={leg.cancelled} />
      {b?.profile && !leg.cancelled && (
        <MiniRide profile={b.profile} from={leg.origin} to={leg.destination} along={f.along} done={leg.phase === 'in' || f.step === 'done'} estimated={f.estimated} now={now} />
      )}
      {leg.deadhead && next && <Connection next={next} l={leg} />}
    </a>
  )
}

// ---------------------------------------------------------------- the cards

/** A card's title: centered, its dates and aircraft under it, and the progress line when it has one. */
function CardTitle({ title, sub, steps, href }: { title: string; sub: string; steps?: TripStep[] | null; href?: string }) {
  const inner = (
    <>
      <span className="block text-lg font-bold">{title}</span>
      <span className="block text-sm text-ink-soft">{sub}</span>
      {steps && steps.length > 0 && <TripLine steps={steps} />}
    </>
  )
  return href ? (
    <a href={href} className="block px-4 pt-4 pb-3 text-center">
      {inner}
    </a>
  ) : (
    <div className="px-4 pt-4 pb-3 text-center">{inner}</div>
  )
}

/** Your trip (DECISIONS.md 465): the commute, a flight, an overnight or its summary. */
function TripCard({ now: n, next, nowMs, onChanged, onError }: { now: NowInfo; next: NextFlight | null; nowMs: number; onChanged: () => void; onError: (e: unknown) => void }) {
  const t = n.trip!
  const type = typeOf(t.aircraft?.[0])
  let body: ReactNode = null
  switch (n.state) {
    case 'commute':
      body = n.commute ? (
        <CommuteBody plan={n.commute} part={n.commuteLeg ?? 'out'} />
      ) : n.commuteLeg === 'home' ? (
        <p className="text-sm">
          <span className="block font-semibold">Heading home</span>
          <span className="text-ink-soft">Released {n.day?.release}</span>
        </p>
      ) : (
        <p className="text-sm">
          <span className="block font-semibold">
            Report {t.report.slice(11, 16)}
            {n.minutesToReport != null && <span className="font-normal text-ink-soft"> · {inText(n.minutesToReport)}</span>}
          </span>
          {n.leaveBy && <span className="block font-semibold text-gold-ink">Leave by {n.leaveBy}</span>}
        </p>
      )
      break
    case 'work': {
      const l = next?.leg
      body = !next ? (
        <Loading label="Loading your flight" />
      ) : l ? (
        <MiniFlight leg={l} now={nowMs} next={next} />
      ) : (
        <p className="text-sm text-ink-soft">Release {n.day?.release}</p>
      )
      break
    }
    case 'layover':
      body = n.night ? <LayoverCard key={n.night.night} night={n.night} now={nowMs} onChanged={onChanged} onError={onError} /> : null
      break
    case 'done':
      body = <DoneBody now={n} />
      break
  }
  return (
    <Card className="mt-0!">
      <CardTitle title={`Your Trip • ${t.code}`} sub={`${days(t.firstDay, t.lastDay)}${type ? ` • ${type}` : ''}`} steps={n.steps} href={tripHref(t)} />
      {body && <div className="border-t border-ink/10 p-4">{body}</div>}
    </Card>
  )
}

/** The dates a flight flies: its day, and the next when it lands then. */
function flightDays(l: LegLive) {
  const dep = new Date(l.departureUtc)
  const arr = new Date(l.times.in)
  const iso = (d: Date) => `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`
  return days(l.date, iso(arr) > iso(dep) ? iso(arr) : l.date)
}

/** One flight (yours, a friend's or one you track): its title, then the flight, small, until 6 hours after it's in. */
function FlightCard({ title, leg, friend, nowMs }: { title: string; leg: LegLive; friend?: string; nowMs: number }) {
  const type = typeOf(leg.aircraft)
  return (
    <Card className="mt-0!">
      <CardTitle title={title} sub={`${flightDays(leg)}${type ? ` • ${type}` : ''}`} />
      <div className="border-t border-ink/10 p-4">
        <MiniFlight leg={leg} friend={friend} now={nowMs} title={false} />
      </div>
    </Card>
  )
}

/** A friend's trip (DECISIONS.md 465): their flight, their overnight (where, and how long to their next flight), or a summary without pay. */
function FriendTripCard({ c, nowMs }: { c: FriendNow; nowMs: number }) {
  const type = typeOf(c.aircraft)
  let body: ReactNode
  switch (c.state) {
    case 'flight':
      body = c.leg ? <MiniFlight leg={c.leg} friend={c.friendId} now={nowMs} /> : <p className="text-sm text-ink-soft">Flying today</p>
      break
    case 'overnight':
      body = (
        <p className="text-sm">
          <span className="block text-lg font-bold">Overnight · {c.overnightCity}</span>
          {c.nextFlightUtc && (
            <span className="text-ink-soft">
              Next flight{c.nextFlight ? ` ${c.nextFlight}` : ''} in {untilText(Date.parse(c.nextFlightUtc) - nowMs)}
            </span>
          )}
        </p>
      )
      break
    case 'summary':
      body = c.done && (
        <div>
          <p className="mb-3 text-lg font-bold">Trip Done</p>
          <span className="grid grid-cols-4 gap-2">
            <Tile label="Flights" value={c.done.flights} />
            <Tile label="Block" value={hm(c.done.blockMinutes)} />
            <Tile label="Away" value={hm(c.done.tafbMinutes)} />
            <Tile label="Nights" value={c.done.nights} />
          </span>
        </div>
      )
      break
    default:
      body = <p className="text-sm text-ink-soft">On a trip{c.endUtc ? ` · back ${monthDay(c.endUtc)} at ${clock(Date.parse(c.endUtc))}` : ''}</p>
  }
  return (
    <Card className="mt-0!">
      <CardTitle title={`${c.name}'s Trip`} sub={`${days(c.firstDay, c.lastDay)}${type ? ` • ${type}` : ''}`} steps={c.steps} href="#/flights/friends" />
      <div className="border-t border-ink/10 p-4">{body}</div>
    </Card>
  )
}

/** Nothing happening now: the next trip in one line. */
function NothingNow({ now: n }: { now: NowInfo }) {
  const t = n.trip
  if (!t) return <p className="px-1 text-sm text-ink-soft">No trips coming up.</p>
  return (
    <a href={tripHref(t)} className="block px-1 text-sm">
      <span className="font-semibold">Next trip · {monthDay(t.firstDay)}</span>
      {n.minutesToReport != null && <span className="text-ink-soft"> · {inText(n.minutesToReport)}</span>}
    </a>
  )
}

/**
 * The Now section (DECISIONS.md 465): a card for each trip or flight happening now, in this order: your trip, your flights,
 * your friends' trips, their flights, the flights you track. With none, the next trip in one line.
 */
export function NowSection({ now, next, cards, onChanged, onError }: { now: NowInfo; next: NextFlight | null; cards: NowCards | null; onChanged: () => void; onError: (e: unknown) => void }) {
  const nowMs = useNow(5_000)
  const list: ReactNode[] = []
  if (now.state !== 'off' && now.trip) list.push(<TripCard key="trip" now={now} next={next} nowMs={nowMs} onChanged={onChanged} onError={onError} />)
  for (const l of cards?.flights ?? []) list.push(<FlightCard key={`f${l.id}`} title={`Your Flight • ${flightCode(l.flight, l.carrier)}`} leg={l} nowMs={nowMs} />)
  for (const c of (cards?.friends ?? []).filter((x) => x.kind === 'trip')) list.push(<FriendTripCard key={`t${c.friendId}${c.firstDay}`} c={c} nowMs={nowMs} />)
  for (const c of (cards?.friends ?? []).filter((x) => x.kind === 'flight' && x.leg))
    list.push(<FlightCard key={`ff${c.leg!.id}`} title={`${c.name}'s Flight • ${flightCode(c.leg!.flight, c.leg!.carrier)}`} leg={c.leg!} friend={c.friendId} nowMs={nowMs} />)
  for (const l of cards?.tracked ?? []) list.push(<FlightCard key={`k${l.id}`} title={`Tracked Flight • ${flightCode(l.flight, l.carrier)}`} leg={l} nowMs={nowMs} />)
  return (
    <section className="mt-8" aria-label="Now">
      <SectionTitle title="Now" />
      {list.length > 0 ? <div className="space-y-4">{list}</div> : <NothingNow now={now} />}
    </section>
  )
}
