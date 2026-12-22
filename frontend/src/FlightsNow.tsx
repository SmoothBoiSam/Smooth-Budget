import { PinHereButton } from './PinHere'
import { useEffect, useState, type FormEvent, type ReactNode } from 'react'
import { flightsApi, tripHref, type LegLive, type NextFlight, type NowInfo, type NowNight, type OvernightRef, type Timing } from './api'
import { typeName } from './aircraft'
import { RideCard } from './AltitudeGraph'
import { CommuteLine } from './Commute'
import { shortDay } from './days'
import FlightsMap, { type MapLine, type MapPin, type MapPlane, type Spot } from './FlightsMap'
import { formatCents } from './format'
import { icons } from './icons'
import { clock, liveFlight, STEP, untilText, useNow, usePlanePosition } from './legPhases'
import { NextFlightCard } from './NextFlight'
import { saved } from './offline'
import { fieldCls } from './pets'
import { Button, Card, Chevron, Pill, SectionTitle } from './ui'

// The Now section at the top of Flights (L13, DECISIONS.md 430): what's going on right now, from the server's state and
// the live flight. A day off shows the next trip; before report, the train and the first flight; at the airport, the
// gate, the plane coming in and the countdowns; in the air, the map and the phase; on an overnight, the van and the
// hotel; after the last release, the train home and what the trip came to. A deadhead shows passenger mode.

const MIN = 60_000
const pad = (n: number) => String(n).padStart(2, '0')
const hm = (m: number) => `${Math.floor(m / 60)}:${pad(Math.abs(m % 60))}`
const dayRange = (first: string, last: string) => (first === last ? shortDay(first) : `${shortDay(first)} – ${shortDay(last)}`)
const spotOf = (a: { lat: number | null; lon: number | null } | null): Spot | null => (a && a.lat != null && a.lon != null ? { lat: a.lat, lon: a.lon } : null)
/** Boarding by carrier when nothing is saved yet: United Express boards 25 minutes out (L13). */
const FALLBACK: Timing = { boarding: 25, taxiOut: 15, climb: 20, descent: 25, taxiIn: 8 }

function inText(min: number) {
  if (min <= 0) return 'now'
  if (min < 60) return `in ${min} min`
  if (min < 24 * 60) return `in ${Math.floor(min / 60)} h${min % 60 ? ` ${min % 60} min` : ''}`
  const d = Math.floor(min / 1440)
  return `in ${d} ${d === 1 ? 'day' : 'days'}`
}

/** The gate line: "Gate B12 · Terminal B". */
function Gate({ gate, terminal, big = false }: { gate?: string | null; terminal?: string | null; big?: boolean }) {
  if (!gate && !terminal) return <span className="text-sm text-ink-soft">Gate not posted yet</span>
  return (
    <span className={big ? 'text-2xl font-bold' : 'text-sm font-semibold'}>
      {gate ? `Gate ${gate}` : ''}
      {gate && terminal ? <span className="text-ink-soft font-normal text-sm"> · Terminal {terminal}</span> : terminal ? `Terminal ${terminal}` : ''}
    </span>
  )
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
    <p className="mt-2 rounded-2xl bg-ink/[0.04] px-3 py-2 text-xs">
      <span className="text-ink-soft">Your connection: </span>
      <span className="font-semibold">
        {c.flight} to {c.destination} at {clock(leaves)}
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

/** The altitude graph and ride from the briefing kept on the phone, when there is one (L13), with the plane on it while it flies. */
function Ride({ l, now }: { l: LegLive; now: number }) {
  const b = saved.briefing(l.id)
  const flying = !l.cancelled && (l.phase === 'out' || l.phase === 'air')
  const pos = usePlanePosition(l.id, flying)
  if (!b?.profile) return null
  const f = liveFlight(l, b.timing, pos, now, b.profile.cruiseFeet)
  return (
    <RideCard
      profile={b.profile}
      live={f.along != null ? { along: f.along, feet: f.feet, track: pos?.trail?.map((t) => ({ utc: t.utc, feet: t.feet })) } : null}
    />
  )
}

/** At the airport before departure (L13): the gate, the plane coming in when it's late, and boarding then departure. */
function AirportCard({ next, l, now }: { next: NextFlight; l: LegLive; now: number }) {
  const t = saved.briefing(l.id)?.timing ?? FALLBACK
  const out = Date.parse(l.times.out)
  const boarding = out - t.boarding * MIN
  const i = l.inbound
  const late = i && !i.landed && i.lands && ((i.spareMinutes ?? 99) < 20 || (i.lateMinutes ?? 0) >= 10)
  return (
    <Card className="mt-0!">
      <a href={`#/flights/leg/${l.id}`} className="block p-5">
        <span className="flex flex-wrap items-center justify-between gap-2">
          <span className="font-semibold">
            {l.flight} · {l.origin} → {l.destination}
          </span>
          {l.cancelled ? <Pill tone="danger">Cancelled</Pill> : l.delayMinutes != null && l.delayMinutes >= 5 ? <Pill tone="todo">{l.delayMinutes} min late</Pill> : <Pill tone="good">On time</Pill>}
        </span>
        <span className="mt-2 block">
          <Gate gate={l.gate} terminal={l.terminal} big />
        </span>
        {late && (
          <span className="mt-2 block text-sm">
            <span className="text-ink-soft">Your plane{i!.flight ? ` (${i!.flight}${i!.from ? ` from ${i!.from}` : ''})` : ''} lands </span>
            <span className="font-semibold text-gold-ink">{i!.lands}</span>
            {i!.lateMinutes != null && i!.lateMinutes >= 5 ? <span className="text-ink-soft">, {i!.lateMinutes} min late</span> : null}
            {!i!.left && <span className="text-ink-soft"> · not left yet</span>}
          </span>
        )}
        {!l.cancelled && (
          <span className="mt-3 grid grid-cols-2 gap-3">
            {l.deadhead ? (
              <span className="col-span-2 text-sm text-ink-soft">
                {l.personal ? "You're a passenger on this one: just enjoy the ride." : "You're riding as a passenger: board with them."}
              </span>
            ) : now < boarding ? (
              <Countdown label="Boarding" at={boarding} now={now} />
            ) : (
              <span className="block">
                <span className="text-xs text-ink-soft">Boarding</span>
                <span className="block text-2xl font-bold text-good">Now</span>
              </span>
            )}
            <Countdown label={l.times.outKind === 'expected' ? 'Departs (expected)' : 'Departs'} at={out} now={now} />
          </span>
        )}
        {l.deadhead && <Connection next={next} l={l} />}
      </a>
    </Card>
  )
}

/** In the air (L13): the map with the plane, the phase, and where it lands. */
function FlyingCard({ next, l, now, onPhase }: { next: NextFlight; l: LegLive; now: number; onPhase: () => void }) {
  const pos = usePlanePosition(l.id, true)
  // The feed saw a takeoff or landing first: Flights again, for the new times.
  const seenPhase = pos?.phase
  useEffect(() => {
    if (seenPhase && seenPhase !== l.phase) onPhase()
  }, [seenPhase, l.phase, onPhase])
  const b = saved.briefing(l.id)
  const f = liveFlight(l, b?.timing ?? FALLBACK, pos, now, b?.profile?.cruiseFeet)
  const step = f.step
  const from = spotOf(next.from)
  const to = spotOf(next.to)
  // The same as the flight's page: the plan dotted gray, the trail blue, the plane where it is.
  const lines: MapLine[] = from && to ? [{ from, to, kind: 'plan' }] : []
  const pins: MapPin[] = [...(from ? [{ at: from, label: l.origin, kind: 'airport' as const }] : []), ...(to ? [{ at: to, label: l.destination, kind: 'airport' as const }] : [])]
  const plane: MapPlane | null = pos ? { at: { lat: pos.lat, lon: pos.lon }, track: pos.track, label: `${l.tail ?? 'Your plane'} on the map` } : null
  const trail: Spot[] = (pos?.trail ?? []).map((p) => ({ lat: p.lat, lon: p.lon }))
  if (plane && trail.length > 0 && f.airborne) trail.push(plane.at)
  const lands = Date.parse(l.times.on ?? l.times.in)
  return (
    <section>
      <FlightsMap lines={lines} pins={pins} plane={plane} trail={trail} radar bleed height={260} label={`Map of flight ${l.flight}, ${l.origin} to ${l.destination}`} />
      <a href={`#/flights/leg/${l.id}`} className="neu mt-3 block rounded-3xl p-5">
        <span className="flex flex-wrap items-center justify-between gap-2">
          <span className="font-semibold">
            {l.flight} · {l.origin} → {l.destination}
          </span>
          {step !== 'before' && step !== 'done' && <Pill tone="good">{STEP[step].title}</Pill>}
        </span>
        <span className="mt-1 block text-sm">
          {f.airborne && pos?.altitudeFeet ? `${pos.altitudeFeet.toLocaleString()} ft · ` : ''}
          Lands {clock(lands)}
          {l.arrivalGate ? ` · gate ${l.arrivalGate}` : ''}
          <span className="text-ink-soft"> · {untilText(lands - now)}</span>
        </span>
        {l.deadhead && <Connection next={next} l={l} />}
      </a>
    </section>
  )
}

function Stars({ value, onPick }: { value: number | null; onPick: (n: number | null) => void }) {
  return (
    <span role="radiogroup" aria-label="Your rating" className="inline-flex gap-1">
      {[1, 2, 3, 4, 5].map((n) => (
        <button
          key={n}
          type="button"
          role="radio"
          aria-checked={value === n}
          aria-label={`${n} ${n === 1 ? 'star' : 'stars'}`}
          onClick={() => onPick(value === n ? null : n)}
          className={`text-xl leading-none ${value != null && n <= value ? 'text-gold' : 'text-ink/20'}`}
        >
          ★
        </button>
      ))}
    </span>
  )
}

/** A time on this phone's clock as "HH:mm", for the van input. */
const localHm = (iso: string) => {
  const d = new Date(iso)
  return `${pad(d.getHours())}:${pad(d.getMinutes())}`
}

/** The overnight (L13): the van, asked after you land; the hotel on the map; amenities, your rating and notes. */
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
      const o = await flightsApi.overnight(night.overnightId)
      await flightsApi.updateOvernight(night.overnightId, { amenities: o.amenities, shuttlePhone: o.shuttlePhone, notes: o.notes, lat: o.lat, lon: o.lon, rating: n, keepRating: false })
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
          <Stars value={rating} onPick={(n) => void rate(n)} />
        </div>
        {night.amenities.length > 0 && (
          <p className="mt-2 flex flex-wrap gap-1.5">
            {night.amenities.map((a) => (
              <span key={a} className="rounded-full bg-ink/[0.06] px-2.5 py-0.5 text-xs capitalize">
                {a}
              </span>
            ))}
          </p>
        )}
        {night.shuttlePhone && (
          <p className="mt-2 text-sm">
            Shuttle{' '}
            <a href={`tel:${night.shuttlePhone}`} className="font-semibold text-accent">
              {night.shuttlePhone}
            </a>
          </p>
        )}
        {night.notes && <p className="mt-2 whitespace-pre-line text-sm text-ink-soft">{night.notes}</p>}
        <a href={`#/flights/overnight/${night.overnightId}`} className="mt-2 inline-block text-sm font-semibold text-accent">
          Edit Amenities and Notes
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

/** The trip's last release (L13): the train home and what the trip came to. */
function DoneCard({ now: n }: { now: NowInfo }) {
  const t = n.trip!
  const d = n.done
  const h = n.commute?.home
  return (
    <Card className="mt-0!">
      <div className="p-5">
        <p className="mb-3 text-lg font-bold">Trip {t.code} Done</p>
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
        <a href={tripHref(t)} className="mt-3 inline-block text-sm font-semibold text-accent">
          See the Trip
        </a>
      </div>
    </Card>
  )
}

/** A day off (L13): the next trip, short. */
function OffCard({ now: n }: { now: NowInfo }) {
  const t = n.trip
  if (!t)
    return (
      <p className="px-1 text-sm text-ink-soft">No trips coming up.</p>
    )
  const aircraft = (t.aircraft ?? []).map((a) => typeName(a) ?? a).join(', ')
  return (
    <Card className="mt-0!">
      <a href={tripHref(t)} className="flex items-start gap-3 p-5">
        <span className="w-7 shrink-0">{icons.plane}</span>
        <span className="min-w-0 flex-1">
          <span className="block font-semibold">
            Trip {t.code} · {dayRange(t.firstDay, t.lastDay)}
          </span>
          <span className="mt-0.5 block text-sm">
            Report {t.report.slice(11, 16)}
            {n.minutesToReport != null && <span className="text-ink-soft"> · {inText(n.minutesToReport)}</span>}
          </span>
          {n.commute?.out ? (
            <CommuteLine plan={n.commute} className="mt-0.5" />
          ) : n.leaveBy ? (
            <span className="mt-0.5 block text-sm font-semibold text-gold-ink">Leave by {n.leaveBy}</span>
          ) : null}
          {aircraft && <span className="mt-0.5 block text-xs text-ink-soft">{aircraft}</span>}
          {t.overnights.length > 0 && <span className="mt-0.5 block truncate text-xs text-ink-soft">Overnights: {t.overnights.join(' · ')}</span>}
        </span>
      </a>
    </Card>
  )
}

/** Before report on a trip day (L13): when to leave and which train. The first flight is Up Next. */
function CommuteCardNow({ now: n }: { now: NowInfo }) {
  const t = n.trip!
  return (
    <>
      <Card className="mt-0!">
        <a href={tripHref(t)} className="block p-5">
          <span className="block font-semibold">
            Trip {t.code} · report {t.report.slice(11, 16)}
            {n.minutesToReport != null && <span className="font-normal text-ink-soft"> · {inText(n.minutesToReport)}</span>}
          </span>
          {n.commute?.out ? <CommuteLine plan={n.commute} className="mt-1" /> : n.leaveBy ? <span className="mt-1 block text-sm font-semibold text-gold-ink">Leave by {n.leaveBy}</span> : null}
        </a>
      </Card>
    </>
  )
}

/** On duty (L13): the flight you're on or the next one, at the airport or in the air; between flights, the next one. */
function WorkCard({ now: n, next, nowMs, onChanged }: { now: NowInfo; next: NextFlight | null; nowMs: number; onChanged: () => void }) {
  const l = next?.leg
  if (!next || !l || l.date > (n.day?.date ?? l.date))
    return (
      <Card className="mt-0!">
        <p className="p-5 text-sm">
          <span className="block font-semibold">Done flying today</span>
          Release {n.day?.release}
          {n.day?.overnight ? ` · overnight in ${n.day.overnight.city ?? n.day.overnight.airport}` : ''}
        </p>
      </Card>
    )
  return (
    <>
      {l.phase === 'before' || l.cancelled ? <AirportCard next={next} l={l} now={nowMs} /> : <FlyingCard next={next} l={l} now={nowMs} onPhase={onChanged} />}
      {!l.cancelled && <Ride l={l} now={nowMs} />}
    </>
  )
}

export function NowSection({ now, next, onChanged, onError }: { now: NowInfo; next: NextFlight | null; onChanged: () => void; onError: (e: unknown) => void }) {
  const nowMs = useNow(5_000)
  const l = next?.leg ?? null
  // Now (DECISIONS.md 453): what you're in right now. Up Next: the step after it. Each opens the same page as My Trips would.
  let current: ReactNode = null
  let upNext: ReactNode = null
  switch (now.state) {
    case 'commute':
      current = <CommuteCardNow now={now} />
      upNext = next && l ? <NextFlightCard next={next} /> : null
      break
    case 'work': {
      current = <WorkCard now={now} next={next} nowMs={nowMs} onChanged={onChanged} />
      // The flight after this one today, else tonight's overnight, else the way home.
      const flyingToday = !!l && l.date <= (now.day?.date ?? l.date)
      const after = flyingToday && next ? next.later.find((x) => x.date === l!.date && !x.cancelled) : undefined
      upNext = after ? <UpNextFlight l={after} /> : now.day?.overnight ? <UpNextNight night={now.day.overnight} /> : <UpNextHome now={now} />
      break
    }
    case 'layover':
      current = now.night ? <LayoverCard key={now.night.night} night={now.night} now={nowMs} onChanged={onChanged} onError={onError} /> : null
      upNext = next && l ? <NextFlightCard next={next} /> : null
      break
    case 'done':
      current = <DoneCard now={now} />
      break
    default: {
      // A personal flight today on a day off (L13): passenger mode, like a deadhead.
      const soon = l?.personal && !l.cancelled && l.phase !== 'in' && Date.parse(l.departureUtc) - nowMs < 16 * 60 * MIN
      if (soon && next && l) current = l.phase === 'before' ? <AirportCard next={next} l={l} now={nowMs} /> : <FlyingCard next={next} l={l} now={nowMs} onPhase={onChanged} />
      upNext = <OffCard now={now} />
    }
  }
  return (
    <>
      {current && (
        <section className="mt-8" aria-label="Now">
          <SectionTitle title="Now" />
          {current}
        </section>
      )}
      {upNext && (
        <section className="mt-8" aria-label="Up Next">
          <SectionTitle title="Up Next" />
          {upNext}
        </section>
      )}
    </>
  )
}

/** Up Next: the flight after this one today, a tap from its page. */
function UpNextFlight({ l }: { l: LegLive }) {
  return (
    <Card className="mt-0!">
      <a href={`#/flights/leg/${l.id}`} className="flex items-start gap-3 p-5">
        <span className="w-7 shrink-0">{icons.plane}</span>
        <span className="min-w-0 flex-1">
          <span className="block font-semibold">
            {l.flight} · {l.origin} → {l.destination}
          </span>
          <span className="mt-0.5 block text-sm text-ink-soft">
            Departs {l.expectedOut ?? l.departure}
            {l.gate ? ` · Gate ${l.gate}` : ''}
            {l.tail ? ` · ${l.tail}` : ''}
          </span>
        </span>
        <Chevron />
      </a>
    </Card>
  )
}

/** Up Next after the day's last flight: tonight's overnight, a tap from its page. */
function UpNextNight({ night }: { night: OvernightRef }) {
  return (
    <Card className="mt-0!">
      <a href={`#/flights/overnight/${night.id}`} className="flex items-start gap-3 p-5">
        <span className="w-7 shrink-0">{icons.hotel}</span>
        <span className="min-w-0 flex-1">
          <span className="block font-semibold">Overnight · {night.city ?? night.airport}</span>
          <span className="mt-0.5 block text-sm text-ink-soft">
            {night.hotel ?? 'Hotel not listed yet'}
            {night.layoverMinutes ? ` · ${hm(night.layoverMinutes)} layover` : ''}
          </span>
        </span>
        <Chevron />
      </a>
    </Card>
  )
}

/** Up Next on the trip's last day: the way home. */
function UpNextHome({ now: n }: { now: NowInfo }) {
  const h = n.commute?.home
  return (
    <Card className="mt-0!">
      <a href={n.trip ? tripHref(n.trip) : '#/flights/trips'} className="flex items-start gap-3 p-5">
        <span className="w-7 shrink-0">{icons.days}</span>
        <span className="min-w-0 flex-1">
          <span className="block font-semibold">{h ? `Train home at ${h.train.departs}` : 'Home'}</span>
          <span className="mt-0.5 block text-sm text-ink-soft">
            Release {n.day?.release}
            {h?.home ? ` · home about ${h.home}` : ''}
          </span>
        </span>
        <Chevron />
      </a>
    </Card>
  )
}
