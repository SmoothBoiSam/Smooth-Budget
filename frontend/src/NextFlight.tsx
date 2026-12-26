import { useCallback, useEffect, useState, type FormEvent, type ReactNode } from 'react'
import { ApiError, flightsApi, type AirportOps, type Briefing, type CommutePlan, type LegLive, type LiveSettings, type NextFlight, type PlanePosition, type RonInfo } from './api'
import { typeName } from './aircraft'
import { shortDay } from './days'
import { CommuteLine } from './Commute'
import { LiveBadge, PhaseCard } from './FlightLive'
import { askPlaneNow, friendKey, liveFlight, useLiveResume, useNow, usePlanePosition, usePullToRefresh, useSaveBriefings } from './legPhases'
import FlightsMap, { type MapArea, type MapLine, type MapPin, type MapPlane, type MapReport, type Spot } from './FlightsMap'
import { formatCents } from './format'
import { icons } from './icons'
import { FLIGHTS_BACK, usePageTitle } from './nav'
import { RideCard, RideKey } from './AltitudeGraph'
import { saved, useOnline } from './offline'
import { fieldCls, labelCls } from './pets'
import { Field } from './PetsParts'
import { WatchBubble } from './FlightSearch'
import { flightCode } from './flightCode'
import { guessPlane } from './planeGuess'
import { BackPill, Button, Card, ErrorNotice, Loading, Page, PageHeader, Pill, Row, Rows, Section, smallBtn, smallBtnOn } from './ui'

// Live flight data (Smooth Life plan 5.4, L7; DECISIONS.md 412): your next flight with its plane, the plane coming in for
// it, the times as flown, whether the plane stays overnight (RON) with your checklist, weather and delays at both ends, and
// the plane on the map while it flies. L8 (DECISIONS.md 413–414): the page runs from a briefing kept on the phone, so it
// works without wifi. L13 (DECISIONS.md 443): the flight and both ends at the top, then the plane, the phase, the ride and
// the map; no service.

const message = (e: unknown) => (e instanceof Error ? e.message : 'Something went wrong.')
const spotOf = (a: { lat: number | null; lon: number | null } | null): Spot | null => (a && a.lat != null && a.lon != null ? { lat: a.lat, lon: a.lon } : null)
function useFail(onSignedOut: () => void, setError: (s: string) => void) {
  return useCallback(
    (e: unknown) => {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(message(e))
    },
    [onSignedOut, setError],
  )
}

/** Where the flight is, in a few words. */
function phaseText(l: LegLive, airborne = false) {
  if (l.cancelled) return { text: 'Cancelled', tone: 'danger' as const }
  if (l.phase === 'in') return { text: `In at ${l.actualIn}`, tone: 'good' as const }
  if (l.phase === 'landed') return { text: 'Landed', tone: 'good' as const }
  if (l.phase === 'air' || airborne) return { text: 'In the air', tone: 'good' as const }
  if (l.phase === 'out') return { text: 'Left the gate', tone: 'good' as const }
  if (l.delayMinutes != null && l.delayMinutes >= 5) return { text: `${l.delayMinutes} min late`, tone: 'todo' as const }
  return { text: 'On time', tone: undefined }
}

const ronText = (r: RonInfo) => (r.state === 'yes' ? 'RON' : 'No RON')

function InboundLine({ leg }: { leg: LegLive }) {
  const i = leg.inbound
  if (!i || !i.lands || leg.phase !== 'before') return null
  const spare = i.spareMinutes
  return (
    <span className="mt-1 block text-xs">
      <span className="text-ink-soft">Your plane{i.flight ? ` (${i.flight}${i.from ? ` from ${i.from}` : ''})` : ''}: </span>
      <span className="font-semibold">
        {i.landed ? `landed ${i.lands}` : `lands ${i.lands}`}
        {i.lateMinutes != null && i.lateMinutes >= 5 ? `, ${i.lateMinutes} min late` : ''}
      </span>
      {spare != null && !i.landed && (
        <span className={spare < 0 ? 'font-semibold text-danger' : 'text-ink-soft'}>
          {spare < 0 ? ` · ${-spare} min after you're due out` : ` · ${spare} min before you leave`}
        </span>
      )}
      {!i.left && !i.landed && <span className="text-ink-soft"> · not left yet</span>}
    </span>
  )
}

/** The next flight on Flights home: tap for its page. */
export function NextFlightCard({ next, commute }: { next: NextFlight; commute?: CommutePlan | null }) {
  // The next flight and the rest of its day are kept on the phone, for flights without wifi (L8).
  useSaveBriefings(next)
  const l = next.leg
  if (!l) return null
  const p = phaseText(l)
  return (
    <Card className="mt-0!">
      <a href={`#/flights/leg/${l.id}`} className="flex items-start gap-3 p-5">
        <span className="w-7 shrink-0">{icons.plane}</span>
        <span className="min-w-0 flex-1">
          <span className="flex flex-wrap items-center justify-between gap-2">
            <span className="font-semibold">
              {flightCode(l.flight, l.carrier)} · {l.origin} → {l.destination}
            </span>
            <Pill tone={p.tone}>{p.text}</Pill>
          </span>
          <span className="mt-0.5 block text-sm">
            {shortDay(l.date)} · {l.departure}–{l.arrival}
            {l.expectedOut && l.delayMinutes != null && l.delayMinutes >= 5 ? <span className="font-semibold text-gold-ink"> · expected {l.expectedOut}</span> : null}
          </span>
          {l.tail && (
            <span className="mt-0.5 block text-xs text-ink-soft">
              <span className="font-semibold text-ink">{l.tail}</span>
              {l.tailSource === 'schedule' ? ' (planned)' : l.tailSource === 'yours' ? ' (yours)' : ''}
              {typeName(l.aircraft) ? ` · ${typeName(l.aircraft)}` : ''}
              {l.tailFrom && l.tailSource === 'live' ? <span className="font-semibold text-gold-ink"> · changed from {l.tailFrom}</span> : null}
              {l.wifi === false ? ' · no wifi expected' : ''}
            </span>
          )}
          {l.phase === 'before' && (l.gate || l.terminal) && (
            <span className="mt-0.5 block text-sm font-semibold">
              {l.gate ? `Gate ${l.gate}` : ''}
              {l.terminal ? <span className="font-normal text-ink-soft">{l.gate ? ' · ' : ''}Terminal {l.terminal}</span> : null}
            </span>
          )}
          {l.deadhead && !l.personal && <span className="mt-0.5 block text-xs font-semibold text-ink-soft">Deadhead: riding as a passenger</span>}
          {commute && l.phase === 'before' && <CommuteLine plan={commute} className="mt-1" />}
          <InboundLine leg={l} />
          {l.ron && l.ron.state !== 'no' && (
            <span className="mt-1.5 inline-block rounded-full bg-gold/20 px-2.5 py-0.5 text-[11px] font-bold text-gold-ink">{ronText(l.ron)}</span>
          )}
        </span>
      </a>
      {next.data.state !== 'on' && <p className="px-5 pb-4 text-xs text-ink-soft">{next.data.note}</p>}
    </Card>
  )
}

// ---------------------------------------------------------------- the flight's page

/** Moves the plane on from where it was last seen, at its speed and heading, for up to two minutes. */
function glide(p: PlanePosition, nowMs: number): Spot {
  if (p.onGround || !p.speedKnots || p.track == null) return { lat: p.lat, lon: p.lon }
  const seconds = Math.min(120, Math.max(0, (nowMs - Date.parse(p.seenUtc)) / 1000))
  const nm = (p.speedKnots * seconds) / 3600
  const rad = (p.track * Math.PI) / 180
  const lat = p.lat + (nm * Math.cos(rad)) / 60
  const lon = p.lon + (nm * Math.sin(rad)) / (60 * Math.cos((p.lat * Math.PI) / 180))
  return { lat, lon }
}

/** A time in the airport's own zone, with the zone ("1:58 PM MST"); on the phone's clock when the zone isn't known. */
function localTime(iso: string, zone: string | null | undefined) {
  const opts: Intl.DateTimeFormatOptions = { hour: 'numeric', minute: '2-digit' }
  try {
    return new Date(iso).toLocaleTimeString('en-US', zone ? { ...opts, timeZone: zone, timeZoneName: 'short' } : opts)
  } catch {
    return new Date(iso).toLocaleTimeString('en-US', opts)
  }
}

const hoursMinutes = (m: number) => `${Math.floor(m / 60)}h ${String(m % 60).padStart(2, '0')}m`

/** The airport's operations now, from the FAA (DECISIONS.md 474): on time green, delays yellow, a ground stop or closed red. */
const OPS: Record<AirportOps['level'], string> = { ok: 'bg-good text-white', delay: 'bg-gold text-[#2a2c33]', stop: 'bg-danger text-white' }
function OpsPill({ ops }: { ops: AirportOps | null | undefined }) {
  if (!ops) return <span className="text-xs text-ink-soft">—</span>
  return (
    <>
      <span className={`inline-block rounded-2xl px-2.5 py-0.5 text-[11px] leading-snug font-bold ${OPS[ops.level]}`}>{ops.text}</span>
      {ops.reason && <span className="mt-0.5 block text-[11px] text-ink-soft">{ops.reason}</span>}
    </>
  )
}

/**
 * The flight's title and both ends (L13, DECISIONS.md 443), on the page with no card: the flight and its day (the same number
 * flies the same route every day), the miles and block, the live badge; then each airport side by side, departure left and
 * arrival right: code, town, flight rules, gate, the scheduled time and the actual or estimated one, in its own local time.
 */
/**
 * Where's This Plane (DECISIONS.md 455): the flight this leg's plane is on now, else its next one, from its tail number,
 * opened as its own flight page (the plane coming in for yours, with its own map and times).
 */
function WherePlane({ id, onError }: { id: string; onError: (e: unknown) => void }) {
  const [busy, setBusy] = useState(false)
  async function go() {
    setBusy(true)
    try {
      const r = await flightsApi.planeFlight(id)
      if (r.id && r.id !== id) window.location.hash = `#/flights/leg/${r.id}`
      else if (r.id === id) window.scrollTo({ top: 0, behavior: 'smooth' })
    } catch (e) {
      onError(e)
    } finally {
      setBusy(false)
    }
  }
  return (
    <button type="button" disabled={busy} onClick={() => void go()} className={smallBtn}>
      {busy ? 'Finding it…' : "Where's This Plane"}
    </button>
  )
}

/**
 * The plane (DECISIONS.md 465): its tail, big; where the tail comes from, the type and any change on one line; the plane
 * coming in; Where's This Plane at the top right.
 */
export function AircraftSection({ l, action }: { l: LegLive; action?: ReactNode }) {
  return (
    <Section title="Aircraft" action={action}>
      <div>
        <span className="block text-2xl font-bold tracking-wide">{l.tail ?? 'Tail not known yet'}</span>
        <span className="block text-xs text-ink-soft">
          {l.tailSource === 'live' ? 'Assigned' : l.tailSource === 'yours' ? 'Yours' : 'Planned on your schedule'}
          {typeName(l.aircraft) ? ` · ${typeName(l.aircraft)}` : ''}
          {l.tailFrom && <span className="font-semibold text-gold-ink"> · Changed from {l.tailFrom}</span>}
        </span>
        <InboundLine leg={l} />
      </div>
    </Section>
  )
}

/**
 * Both ends of a flight, side by side (DECISIONS.md 443): departure left and arrival right, each with its code, town, gate,
 * the scheduled time and the actual or estimated one, in its own local time. On the flight's page, each airport's operations
 * from the FAA too (DECISIONS.md 474).
 */
export function FlightSides({ l, data, ops }: { l: LegLive; data: { from: NextFlight['from']; to: NextFlight['to'] }; ops?: (code: string) => AirportOps | null | undefined }) {
  const postedIn = l.postedArrivalUtc ?? l.arrivalUtc
  const late = (iso: string, posted: string) => Date.parse(iso) - Date.parse(posted) >= 5 * 60_000
  const now2 = (kind: string, iso: string, posted: string, zone: string | null | undefined, gone: string, done: string) =>
    kind === 'posted' ? null : { label: kind === 'actual' ? done : gone, time: localTime(iso, zone), late: late(iso, posted) }
  const sides = [
    {
      code: l.origin,
      place: data.from?.location ?? data.from?.city ?? null,
      gate: l.gate,
      terminal: l.terminal,
      posted: localTime(l.departureUtc, l.originZone),
      now: now2(l.times.outKind, l.times.out, l.departureUtc, l.originZone, 'Estimated', 'Departed'),
    },
    {
      code: l.destination,
      place: data.to?.location ?? data.to?.city ?? null,
      gate: l.arrivalGate,
      terminal: l.arrivalTerminal,
      posted: localTime(postedIn, l.destinationZone),
      now: now2(l.times.inKind, l.times.in, postedIn, l.destinationZone, 'Estimated', 'Arrived'),
    },
  ]
  return (
    <div className="grid grid-cols-2 gap-x-4 px-1">
      {sides.map((x, i) => (
        <div key={x.code} className={i === 0 ? 'text-left' : 'text-right'}>
          <span className="block text-3xl font-bold tracking-wide">{x.code}</span>
          <span className="block min-h-5 truncate text-sm text-ink-soft">{x.place ?? ''}</span>
          {ops && (
            <span className="mt-1.5 block">
              <OpsPill ops={ops(x.code)} />
            </span>
          )}
          <span className="mt-1.5 block text-sm">
            {x.gate ? (
              <>
                <span className="text-ink-soft">Gate </span>
                <span className="font-semibold">{x.gate}</span>
              </>
            ) : x.terminal ? (
              <>
                <span className="text-ink-soft">Terminal </span>
                <span className="font-semibold">{x.terminal}</span>
              </>
            ) : (
              <span className="text-ink-soft">Gate —</span>
            )}
          </span>
          <span className="mt-2 block text-[11px] text-ink-soft">Scheduled</span>
          <span className="block text-sm font-semibold tabular-nums">{x.posted}</span>
          <span className="mt-2 block text-[11px] text-ink-soft">{x.now?.label ?? (i === 0 ? 'Departs' : 'Arrives')}</span>
          <span className={`block text-xl font-bold tabular-nums ${!x.now ? 'text-ink-soft' : x.now.late ? 'text-gold-ink' : 'text-good'}`}>{x.now?.time ?? '—'}</span>
        </div>
      ))}
    </div>
  )
}

function FlightHead({ l, data, brief, live, now }: { l: LegLive; data: NextFlight; brief: Briefing; live: boolean; now: number }) {
  const code = flightCode(l.flight, l.carrier)
  usePageTitle(`Flight ${code}`)
  const day = new Date(`${l.date}T12:00:00`).toLocaleDateString('en-US', { weekday: 'short', month: 'short', day: 'numeric', year: 'numeric' })
  const postedIn = l.postedArrivalUtc ?? l.arrivalUtc
  const block = l.blockMinutes ?? Math.round((Date.parse(postedIn) - Date.parse(l.departureUtc)) / 60_000)
  const opsAt = (c: string) => brief.weather?.airports.find((a) => a.airport === c)?.ops
  return (
    <section aria-label={`Flight ${code}`}>
      <div className="mt-3 text-center">
        <h1 className="text-2xl font-bold tracking-tight">Flight {code}</h1>
        <p className="mt-0.5 text-sm font-semibold">{day}</p>
        <p className="text-sm text-ink-soft">
          {[l.miles != null ? `${l.miles.toLocaleString()} mi` : null, block > 0 ? `${hoursMinutes(block)} block` : null].filter(Boolean).join(' · ')}
        </p>
        <div className="mt-2 flex flex-wrap items-center justify-center gap-2">
          <LiveBadge live={live} savedUtc={brief.savedUtc} now={now} />
          {/* The plane staying the night: a label by the live badge (DECISIONS.md 455). */}
          {l.ron && l.ron.state !== 'no' && <span className="rounded-full bg-gold/20 px-2.5 py-0.5 text-[11px] font-bold text-gold-ink">{ronText(l.ron)}</span>}
          {l.cancelled && <span className="rounded-full bg-danger/15 px-2.5 py-0.5 text-[11px] font-bold text-danger">Cancelled</span>}
          {l.deadhead && !l.personal && <span className="rounded-full bg-ink/[0.08] px-2.5 py-0.5 text-[11px] font-bold text-ink-soft">Deadhead</span>}
          {l.personal && <span className="rounded-full bg-ink/[0.08] px-2.5 py-0.5 text-[11px] font-bold text-ink-soft">Personal</span>}
          {l.wifi === false && <span className="rounded-full bg-gold/20 px-2.5 py-0.5 text-[11px] font-bold text-gold-ink">No wifi expected</span>}
        </div>
      </div>
      <div className="mt-5">
        <FlightSides l={l} data={data} ops={opsAt} />
      </div>
    </section>
  )
}

/** What the flight map shows (DECISIONS.md 473): all on until you turn one off, remembered on this phone. */
type MapLayers = { radar: boolean; areas: boolean; reports: boolean }
const LAYERS_KEY = 'flight-map-layers'
function useMapLayers(): [MapLayers, (v: MapLayers) => void] {
  const [layers, set] = useState<MapLayers>(() => {
    try {
      return { radar: true, areas: true, reports: true, ...(JSON.parse(localStorage.getItem(LAYERS_KEY) ?? '{}') as Partial<MapLayers>) }
    } catch {
      return { radar: true, areas: true, reports: true }
    }
  })
  const save = (v: MapLayers) => {
    set(v)
    try {
      localStorage.setItem(LAYERS_KEY, JSON.stringify(v))
    } catch {
      // private browsing: just for now
    }
  }
  return [layers, save]
}

function LayerChip({ on, label, onClick }: { on: boolean; label: string; onClick: () => void }) {
  return (
    <button type="button" aria-pressed={on} className={on ? smallBtnOn : smallBtn} onClick={onClick}>
      {label}
    </button>
  )
}

/**
 * A flight's page. `friend`: a friend's flight, read-only, from their own data while they share their flights
 * (DECISIONS.md 465): no tail, RON or tracking controls, and no Where's This Plane.
 */
export function LegScreen({ id, onSignedOut, friend }: { id: string; onSignedOut: () => void; friend?: string }) {
  // The briefing the phone keeps (L8): shown at once, then refreshed while there's a connection. A friend's is kept under
  // its own key, as is its plane.
  const key = friend ? friendKey(friend, id) : id
  const [brief, setBrief] = useState<Briefing | null>(() => saved.briefing(key))
  const [layers, setLayers] = useMapLayers()
  // A flight always opens at its top (DECISIONS.md 452): the app keeps the scroll between pages, so a flight opened from
  // further down a trip would open at its map.
  useEffect(() => {
    window.scrollTo(0, 0)
  }, [id])
  const [live, setLive] = useState(false)
  const [error, setError] = useState<string | null>(null)
  const now = useNow(1_000)
  const online = useOnline()
  const fail = useFail(onSignedOut, setError)
  const load = useCallback(
    () =>
      (friend ? flightsApi.friendBriefing(friend, id) : flightsApi.briefing(id))
        .then((b) => {
          saved.setBriefing(key, b)
          setBrief(b)
          setLive(true)
          setError(null)
        })
        .catch((e: unknown) => {
          setLive(false)
          // No connection, or a gateway in between that can't reach the app (plane wifi): the saved briefing stands, and
          // the badge says how old it is.
          if (e instanceof ApiError && (e.status === 0 || e.status >= 500) && saved.briefing(key)) return
          fail(e)
        }),
    [id, key, friend, fail],
  )
  const data = brief?.flight ?? null
  const l = data?.leg ?? null
  const flying = !!l && !l.cancelled && (l.phase === 'out' || l.phase === 'air')
  useEffect(() => {
    // Again when the connection comes back; then every minute while the flight is moving, every 2 otherwise. Asking the
    // app costs nothing: the server keeps the answers.
    if (online) void load()
    const t = window.setInterval(() => document.visibilityState === 'visible' && navigator.onLine && void load(), flying ? 60_000 : 120_000)
    return () => window.clearInterval(t)
  }, [load, flying, online])
  // Back in front however briefly: the briefing again, and the plane (its hook asks on its own), so the page agrees.
  useLiveResume(load)
  // Pull down from the top to refresh: the briefing and the plane, now.
  const refresh = useCallback(async () => {
    askPlaneNow(key)
    await load()
  }, [key, load])
  const { pull, busy: refreshing } = usePullToRefresh(refresh)

  // The plane: once it has left the gate, and after it's in for the path it flew (DECISIONS.md 465). The plane coming in
  // isn't drawn here any more: Where's This Plane opens its own page. Every 30 seconds, shared with the Now section.
  const track = !!l && !l.cancelled && l.phase !== 'before'
  const pos = usePlanePosition(key, track)
  // The feed saw a takeoff or landing before the briefing did: the briefing again, for the new times.
  const seenPhase = pos?.phase
  const legPhase = l?.phase
  useEffect(() => {
    if (seenPhase && legPhase && seenPhase !== legPhase) void load()
  }, [seenPhase, legPhase, load])

  if (!brief || !data || !l)
    return (
      <Page>
        <PageHeader title="Flight" back={FLIGHTS_BACK} />
        {error && <ErrorNotice message={error} onRetry={() => void load()} />}
        {!error && !data && !online && <p className="mt-6 px-1 text-sm text-ink-soft">You're offline.</p>}
        {!error && !data && online && <Loading label="Loading the flight" />}
      </Page>
    )

  // One picture of the flight (DECISIONS.md 440): the map, the phase card and the ride graph all read it. Offline or not
  // updated yet, the clock moves it on from the last update (DECISIONS.md 465).
  const assume = !(live && online)
  const f = liveFlight(l, brief.timing, pos, now, brief.profile?.cruiseFeet, assume)
  const from = spotOf(data.from)
  const to = spotOf(data.to)
  const lines: MapLine[] = []
  const pins: MapPin[] = []
  const wxAt = (code: string) => brief.weather?.airports.find((a) => a.airport === code)?.now
  // The flight plan, dotted gray: the filed route's waypoints once it's filed, else the straight line; the trail it has
  // flown, blue; the plane where it is now.
  const route = (brief.route ?? []).map(([lat, lon]) => ({ lat, lon }))
  if (route.length >= 2) for (let k = 1; k < route.length; k++) lines.push({ from: route[k - 1], to: route[k], kind: 'plan' })
  else if (from && to) lines.push({ from, to, kind: 'plan' })
  if (from) pins.push({ at: from, label: l.origin, kind: 'airport', title: wxAt(l.origin) ? `${l.origin}: ${wxAt(l.origin)}` : undefined })
  if (to) pins.push({ at: to, label: l.destination, kind: 'airport', title: wxAt(l.destination) ? `${l.destination}: ${wxAt(l.destination)}` : undefined })
  const trail: Spot[] = (pos?.trail ?? []).map((p) => ({ lat: p.lat, lon: p.lon }))
  // Nothing fresh from the plane while it flies: the guess, from its last position along the route (DECISIONS.md 465).
  const offMs = f.phases.find((p) => p.id === 'climb')!.start
  const onMs = f.phases.find((p) => p.id === 'taxiIn')!.start
  const guess = f.estimated ? guessPlane(pos, route, from, to, offMs, onMs, now) : null
  const plane: MapPlane | null = guess
    ? { at: guess.at, track: null, label: `${l.tail ?? 'Your plane'}, estimated` }
    : pos && l.phase !== 'in'
      ? { at: glide(pos, now), track: pos.track, label: `${l.tail ?? 'Your plane'} on the map` }
      : null
  if (plane && trail.length > 0 && (f.airborne || guess)) trail.push(plane.at)
  const reports: MapReport[] = (brief.weather?.reports ?? []).map((x) => ({ lat: x.lat, lon: x.lon, rating: x.rating, seenUtc: x.seenUtc }))
  const areas: MapArea[] = (brief.weather?.areas ?? []).map((x) => ({ area: x.area, rating: x.rating }))
  const severe = [...reports, ...areas, ...(brief.profile ? [...brief.profile.slices, ...brief.profile.bands, ...brief.profile.points] : [])].some((x) => x.rating === 'severe')
  const since = guess?.since ?? (f.estimated && pos ? Date.parse(pos.seenUtc) : null)

  return (
    <Page>
      {/* Pull to refresh: an arrow that follows the pull, then turns while the page asks again. */}
      <div aria-hidden className="pointer-events-none fixed inset-x-0 top-0 z-30 flex justify-center" style={{ transform: `translateY(${refreshing ? 56 : pull - 20}px)`, opacity: refreshing ? 1 : Math.min(1, pull / 70), transition: pull ? 'none' : 'transform 200ms, opacity 200ms' }}>
        <span className={`neu-sm grid size-9 place-items-center rounded-full bg-surface text-ink-soft ${refreshing ? 'animate-spin' : ''}`}>
          <svg viewBox="0 0 24 24" className="size-4" fill="none" stroke="currentColor" strokeWidth={2.5} strokeLinecap="round" strokeLinejoin="round" style={{ transform: refreshing ? undefined : `rotate(${pull >= 70 ? 180 : 0}deg)` }}>
            {refreshing ? <path d="M21 12a9 9 0 1 1-6.2-8.56" /> : <path d="M12 5v14M5 12l7 7 7-7" />}
          </svg>
        </span>
      </div>
      <div className="relative">
        <BackPill {...FLIGHTS_BACK} />
        {!friend && <WatchBubble leg={l} onChanged={() => void load()} />}
      </div>
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      <FlightHead l={l} data={data} brief={brief} live={live && online} now={now} />

      <AircraftSection l={l} action={l.tail && live && !friend ? <WherePlane id={l.id} onError={fail} /> : undefined} />

      <PhaseCard key={l.id} leg={l} timing={brief.timing} now={now} pos={pos} cruiseFeet={brief.profile?.cruiseFeet ?? null} assume={assume} />

      {brief.profile && (
        <RideCard
          profile={brief.profile}
          since={since}
          live={f.along != null ? { along: f.along, feet: f.feet, estimated: f.estimated, track: pos?.trail?.map((t) => ({ utc: t.utc, feet: t.feet })) } : null}
        />
      )}

      {/* The map, out of any card: edge to edge on a phone, as wide as the cards on a bigger screen. */}
      <div className="mt-6">
        <FlightsMap
          lines={lines}
          pins={pins}
          plane={plane}
          trail={trail}
          radar={live && online && layers.radar}
          reports={layers.reports ? reports : []}
          areas={layers.areas ? areas : []}
          bleed
          height={340}
          label={`Map of flight ${flightCode(l.flight, l.carrier)}, ${l.origin} to ${l.destination}`}
        />
        {guess && (
          <p className="mt-2 px-1 text-xs text-ink-soft">
            Plane estimated since {new Date(guess.since).toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', hour12: false })}, from the times
          </p>
        )}
        {/* What the map shows (DECISIONS.md 473), remembered on this phone, then the key for the map and the ride graph. */}
        <div className="mt-3 flex flex-wrap gap-2 px-1" role="group" aria-label="Weather on the map">
          {live && online && <LayerChip on={layers.radar} label="Radar" onClick={() => setLayers({ ...layers, radar: !layers.radar })} />}
          <LayerChip on={layers.areas} label="Advisories" onClick={() => setLayers({ ...layers, areas: !layers.areas })} />
          <LayerChip on={layers.reports} label="Pilot Reports" onClick={() => setLayers({ ...layers, reports: !layers.reports })} />
        </div>
        <RideKey live={f.along != null || trail.length > 1 || (brief.profile?.track.length ?? 0) > 1} severe={severe} />
      </div>


      {data.later.length > 0 && (
        <Card title="Your Next Legs">
          <Rows>
            {data.later.map((x) => (
              <Row
                key={x.id}
                icon={icons.plane}
                label={`${flightCode(x.flight, x.carrier)} · ${x.origin} → ${x.destination}`}
                hint={`${shortDay(x.date)} · ${x.departure}–${x.arrival}${x.tail ? ` · ${x.tail}` : ''}${x.ron && x.ron.state !== 'no' ? ` · ${ronText(x.ron)}` : ''}${x.wifi === false ? ' · no wifi expected' : ''}`}
                href={`#/flights/leg/${x.id}`}
              />
            ))}
          </Rows>
        </Card>
      )}

      <p className="mt-4 px-1 text-xs text-ink-soft">{data.data.note}</p>
    </Page>
  )
}

export function LiveSettingsCard({ onSignedOut }: { onSignedOut: () => void }) {
  const [s, setS] = useState<LiveSettings | null>(null)
  const [code, setCode] = useState('')
  const [list, setList] = useState<string[]>([])
  const [item, setItem] = useState('')
  const [error, setError] = useState<string | null>(null)
  const [saved, setSaved] = useState(false)
  const [busy, setBusy] = useState(false)
  const fail = useFail(onSignedOut, setError)
  useEffect(() => {
    flightsApi
      .liveSettings()
      .then((x) => {
        setS(x)
        setCode(x.operatorCode ?? '')
        setList(x.ronChecklist)
      })
      .catch(fail)
  }, [fail])

  async function save(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setSaved(false)
    try {
      await flightsApi.saveLiveSettings({ operatorCode: code.trim() || null, ronChecklist: list })
      setS(await flightsApi.liveSettings())
      setSaved(true)
      setError(null)
    } catch (err) {
      fail(err)
    } finally {
      setBusy(false)
    }
  }

  if (!s) return error ? <ErrorNotice message={error} /> : <Loading label="Loading live flight data" />
  return (
    <form onSubmit={save} className="neu mt-6 rounded-3xl p-5">
      <h2 className="text-base font-bold">Live Flight Data</h2>
      <p className="mt-1 text-xs text-ink-soft">{s.data.note}</p>
      <Field label="Airline code">
        <input
          className={fieldCls}
          value={code}
          onChange={(e) => setCode(e.target.value.toUpperCase().replace(/[^A-Z]/g, '').slice(0, 3))}
          placeholder="For example ABC"
          aria-describedby="code-help"
        />
      </Field>
      <p id="code-help" className="mt-2 text-xs text-ink-soft">Only flight numbers, tails and airport codes are sent.</p>

      {/* Not a label: a tap on the heading mustn't press the first Remove. */}
      <div className="mt-4">
        <span className={`${labelCls} mb-1.5`}>Overnight (RON) checklist</span>
        <ul className="space-y-2">
          {list.map((x) => (
            <li key={x} className="flex items-center justify-between gap-2 rounded-2xl bg-ink/[0.04] px-3 py-2 text-sm">
              <span>{x}</span>
              <button type="button" className="text-xs font-semibold text-danger" onClick={() => setList(list.filter((y) => y !== x))} aria-label={`Remove ${x}`}>
                Remove
              </button>
            </li>
          ))}
        </ul>
      </div>
      <div className="mt-2 flex gap-2">
        <input className={fieldCls} value={item} onChange={(e) => setItem(e.target.value.slice(0, 60))} placeholder="Add an item" aria-label="Add a checklist item" />
        <button
          type="button"
          className={smallBtn}
          disabled={!item.trim() || list.includes(item.trim())}
          onClick={() => {
            setList([...list, item.trim()])
            setItem('')
          }}
        >
          Add
        </button>
      </div>

      <Button type="submit" disabled={busy} className="mt-4 w-full">
        {busy ? 'Saving…' : 'Save'}
      </Button>
      {saved && <p className="mt-2 text-center text-xs font-semibold text-good">Saved</p>}
      {error && <p className="mt-2 text-center text-xs text-danger">{error}</p>}
      <p className="mt-4 text-xs text-ink-soft">
        Flight data this month: {formatCents(s.data.usedCents)} of ${s.data.capDollars}.
      </p>
    </form>
  )
}
