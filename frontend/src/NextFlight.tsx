import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { createPortal } from 'react-dom'
import { ApiError, flightsApi, type LegLive, type LiveSettings, type NextFlight, type PlanePosition, type RonInfo } from './api'
import { typeName } from './aircraft'
import { shortDay } from './days'
import FlightsMap, { type MapLine, type MapPin, type MapPlane, type Spot } from './FlightsMap'
import { formatCents } from './format'
import { icons } from './icons'
import { FLIGHTS_BACK } from './nav'
import { useResume } from './offline'
import { fieldCls, labelCls } from './pets'
import { Field } from './PetsParts'
import { Button, Card, ErrorNotice, Loading, Page, PageHeader, Pill, Row, Rows, sheetCls, smallBtn, smallBtnOn } from './ui'

// Live flight data (Smooth Life plan 5.4, L7; DECISIONS.md 412): your next flight with its plane, the plane coming in for
// it, the times as flown, whether the plane stays overnight (RON) with your checklist, weather and delays at both ends, and
// the plane on the map while it flies.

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
function phaseText(l: LegLive) {
  if (l.cancelled) return { text: 'Cancelled', tone: 'danger' as const }
  if (l.phase === 'in') return { text: `In at ${l.actualIn}`, tone: 'good' as const }
  if (l.phase === 'landed') return { text: 'Landed', tone: 'good' as const }
  if (l.phase === 'air') return { text: 'In the air', tone: 'good' as const }
  if (l.phase === 'out') return { text: 'Left the gate', tone: 'good' as const }
  if (l.delayMinutes != null && l.delayMinutes >= 5) return { text: `${l.delayMinutes} min late`, tone: 'todo' as const }
  return { text: 'On time', tone: undefined }
}

const ronText = (r: RonInfo) => (r.state === 'yes' ? 'RON' : r.state === 'likely' ? 'RON likely' : 'No RON')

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
export function NextFlightCard({ next }: { next: NextFlight }) {
  const l = next.leg
  if (!l) return null
  const p = phaseText(l)
  return (
    <Card title={l.phase === 'before' ? 'Next flight' : 'This flight'}>
      <a href={`#/flights/leg/${l.id}`} className="flex items-start gap-3 p-5">
        <span className="w-7 shrink-0">{icons.plane}</span>
        <span className="min-w-0 flex-1">
          <span className="flex flex-wrap items-center justify-between gap-2">
            <span className="font-semibold">
              {l.flight} · {l.origin} → {l.destination}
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
            </span>
          )}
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

function TimesCard({ l }: { l: LegLive }) {
  const rows: { label: string; posted: string | null; value: string | null; note?: string }[] = [
    {
      label: 'Leaves',
      posted: l.departure,
      value: l.actualOut ?? l.expectedOut,
      note: l.actualOut ? 'left' : l.expectedOut && l.delayMinutes != null && l.delayMinutes >= 5 ? 'expected' : undefined,
    },
    { label: 'Takes off', posted: null, value: l.actualOff },
    { label: 'Lands', posted: null, value: l.actualOn },
    { label: 'Arrives', posted: l.arrival, value: l.actualIn ?? l.expectedIn, note: l.actualIn ? 'in' : l.expectedIn ? 'expected' : undefined },
  ]
  return (
    <Card title="Times">
      <Rows>
        {rows
          .filter((r) => r.posted || r.value)
          .map((r) => (
            <Row
              key={r.label}
              label={r.label}
              hint={r.posted ? `Posted ${r.posted}` : undefined}
              value={r.value ? `${r.note ? `${r.note[0].toUpperCase()}${r.note.slice(1)} ` : ''}${r.value}` : '—'}
            />
          ))}
      </Rows>
      <p className="px-5 pb-4 text-xs text-ink-soft">Local times at each airport.</p>
    </Card>
  )
}

function TailSheet({ leg, onClose, onSaved, onError }: { leg: LegLive; onClose: () => void; onSaved: () => void; onError: (e: unknown) => void }) {
  const [tail, setTail] = useState(leg.tailSource === 'yours' ? (leg.tail ?? '') : '')
  const [busy, setBusy] = useState(false)
  async function save(value: string | null) {
    setBusy(true)
    try {
      await flightsApi.setTail(leg.id, value)
      onSaved()
    } catch (e) {
      onError(e)
    } finally {
      setBusy(false)
    }
  }
  return createPortal(
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/40" onClick={onClose}>
      <form
        className={sheetCls}
        onClick={(e) => e.stopPropagation()}
        role="dialog"
        aria-label="Your plane for this flight"
        onSubmit={(e: FormEvent) => {
          e.preventDefault()
          void save(tail.trim() || null)
        }}
      >
        <h2 className="text-lg font-bold">Which plane is it?</h2>
        <p className="mt-1 text-sm text-ink-soft">If you know it's a different plane, enter its tail. Yours is used until the flight leaves.</p>
        <Field label="Tail">
          <input className={fieldCls} value={tail} onChange={(e) => setTail(e.target.value.toUpperCase().replace(/[^A-Z0-9]/g, '').slice(0, 10))} placeholder="N123AB" autoFocus />
        </Field>
        <Button type="submit" disabled={busy} className="mt-4 w-full">
          {busy ? 'Saving…' : 'Save'}
        </Button>
        {leg.tailSource === 'yours' && (
          <button type="button" disabled={busy} onClick={() => void save(null)} className="mt-2 w-full rounded-2xl bg-ink/[0.07] py-2.5 text-sm font-semibold text-ink-soft">
            Use the flight data's tail again
          </button>
        )}
        <button type="button" onClick={onClose} className="mt-2 w-full py-2 text-sm font-semibold text-ink-soft">
          Cancel
        </button>
      </form>
    </div>,
    document.body,
  )
}

function RonCard({ leg, onChanged, onError }: { leg: LegLive; onChanged: (r: RonInfo) => void; onError: (e: unknown) => void }) {
  const r = leg.ron!
  const [busy, setBusy] = useState(false)
  async function mark(m: 'yes' | 'no' | null) {
    setBusy(true)
    try {
      await flightsApi.setRon(leg.id, m)
      onChanged({ ...r, state: m ?? (r.source === 'yours' ? 'likely' : r.state), source: m ? 'yours' : r.source === 'yours' ? 'guess' : r.source })
    } catch (e) {
      onError(e)
    } finally {
      setBusy(false)
    }
  }
  async function toggle(item: string) {
    const checked = r.checked.includes(item) ? r.checked.filter((x) => x !== item) : [...r.checked, item]
    onChanged({ ...r, checked })
    try {
      await flightsApi.setChecked(leg.id, checked)
    } catch (e) {
      onError(e)
    }
  }
  const why =
    r.source === 'yours'
      ? 'You set this.'
      : r.source === 'data'
        ? r.nextFlight
          ? `The plane's next flight, ${r.nextFlight}, leaves ${r.nextOut}.`
          : 'From the plane’s next flight.'
        : `Your day ends at ${leg.destination} late, away from base. Confirm when you know.`
  return (
    <Card title="Overnight (RON)">
      <div className="px-5 pt-4">
        <p className="flex items-center gap-2">
          <span className={`rounded-full px-2.5 py-0.5 text-xs font-bold ${r.state === 'no' ? 'bg-ink/[0.07] text-ink-soft' : 'bg-gold/20 text-gold-ink'}`}>{ronText(r)}</span>
          <span className="text-xs text-ink-soft">{why}</span>
        </p>
        <div className="mt-3 flex flex-wrap gap-2">
          <button type="button" disabled={busy} className={r.source === 'yours' && r.state === 'yes' ? smallBtnOn : smallBtn} onClick={() => void mark('yes')}>
            It stays the night
          </button>
          <button type="button" disabled={busy} className={r.source === 'yours' && r.state === 'no' ? smallBtnOn : smallBtn} onClick={() => void mark('no')}>
            It doesn't
          </button>
          {r.source === 'yours' && (
            <button type="button" disabled={busy} className={smallBtn} onClick={() => void mark(null)}>
              Clear
            </button>
          )}
        </div>
      </div>
      {r.state !== 'no' && r.checklist.length > 0 && (
        <ul className="mt-3 divide-y divide-ink/[0.07] border-t border-ink/[0.07]">
          {r.checklist.map((item) => (
            <li key={item}>
              <label className="flex cursor-pointer items-center gap-3 px-5 py-3 text-sm">
                <input type="checkbox" className="size-4 accent-[var(--color-accent)]" checked={r.checked.includes(item)} onChange={() => void toggle(item)} />
                <span className={r.checked.includes(item) ? 'text-ink-soft line-through' : ''}>{item}</span>
              </label>
            </li>
          ))}
        </ul>
      )}
      {r.state === 'no' && <div className="pb-4" />}
    </Card>
  )
}

export function LegScreen({ id, onSignedOut }: { id: string; onSignedOut: () => void }) {
  const [data, setData] = useState<NextFlight | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [pos, setPos] = useState<PlanePosition | null>(null)
  const [now, setNow] = useState(() => Date.now())
  const [editTail, setEditTail] = useState(false)
  const fail = useFail(onSignedOut, setError)
  const load = useCallback(() => flightsApi.leg(id).then(setData).catch(fail), [id, fail])
  useEffect(() => {
    void load()
    // The page stays current while it's open; asking the app costs nothing.
    const t = window.setInterval(() => document.visibilityState === 'visible' && void load(), 120_000)
    return () => window.clearInterval(t)
  }, [load])
  useResume(load)

  const l = data?.leg ?? null
  // The plane on the map: while yours is flying, or while the plane coming in for it is.
  const track = !!l && !l.cancelled && (l.phase === 'out' || l.phase === 'air' || (l.phase === 'before' && !!l.inbound?.left && !l.inbound.landed))
  useEffect(() => {
    if (!track) return
    const ask = () => {
      if (document.visibilityState !== 'visible') return
      flightsApi
        .position(id)
        .then((p) => setPos(p ?? null))
        .catch(() => undefined)
    }
    ask()
    const every = window.setInterval(ask, 60_000)
    const tick = window.setInterval(() => setNow(Date.now()), 2_000)
    return () => {
      window.clearInterval(every)
      window.clearInterval(tick)
    }
  }, [track, id])

  if (!data || !l)
    return (
      <Page>
        <PageHeader title="Flight" back={FLIGHTS_BACK} />
        {error && <ErrorNotice message={error} onRetry={() => void load()} />}
        {!error && !data && <Loading label="Loading the flight" />}
      </Page>
    )

  const from = spotOf(data.from)
  const to = spotOf(data.to)
  const inboundFrom = spotOf(data.inboundFrom)
  const lines: MapLine[] = []
  const pins: MapPin[] = []
  if (inboundFrom && from && l.phase === 'before') {
    lines.push({ from: inboundFrom, to: from })
    pins.push({ at: inboundFrom, label: data.inboundFrom!.code, kind: 'airport', title: `${data.inboundFrom!.code}: where your plane is coming from` })
  }
  if (from && to) lines.push({ from, to, highlight: true })
  if (from) pins.push({ at: from, label: l.origin, kind: 'airport' })
  if (to) pins.push({ at: to, label: l.destination, kind: 'airport' })
  const shown = track && pos ? pos : null
  const plane: MapPlane | null = shown ? { at: glide(shown, now), track: shown.track, label: `${l.tail ?? 'Your plane'} on the map` } : null
  const p = phaseText(l)
  const seen = shown ? Math.max(0, Math.round((now - Date.parse(shown.seenUtc)) / 1000)) : 0

  return (
    <Page>
      <PageHeader title={`Flight ${l.flight}`} sub={`${shortDay(l.date)} · ${l.origin} → ${l.destination}${l.deadhead ? ' · deadhead' : ''}`} back={FLIGHTS_BACK} />
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      <div className="mt-4">
        <FlightsMap lines={lines} pins={pins} plane={plane} height={240} label={`Map of flight ${l.flight}, ${l.origin} to ${l.destination}`} />
        {shown ? (
          <p className="mt-2 px-1 text-xs text-ink-soft">
            <span className="font-semibold text-ink">{l.tail}</span>
            {shown.onGround ? ' on the ground' : shown.altitudeFeet ? ` at ${shown.altitudeFeet.toLocaleString()} ft` : ''}
            {shown.speedKnots && !shown.onGround ? ` · ${shown.speedKnots} kt` : ''} · seen {seen < 60 ? `${seen} s` : `${Math.round(seen / 60)} min`} ago
            {shown.source === 'feed' ? ' · free public feed' : ' · flight-data service'}
          </p>
        ) : track ? (
          <p className="mt-2 px-1 text-xs text-ink-soft">Looking for the plane… It shows here once a receiver picks it up.</p>
        ) : null}
      </div>

      <Card>
        <div className="flex items-start justify-between gap-3 px-5 pt-4">
          <span>
            <span className="block text-2xl font-bold tracking-wide">{l.tail ?? 'Tail not known yet'}</span>
            <span className="block text-xs text-ink-soft">
              {l.tailSource === 'live' ? 'Assigned' : l.tailSource === 'yours' ? 'Yours' : 'Planned on your schedule'}
              {typeName(l.aircraft) ? ` · ${typeName(l.aircraft)}` : ''}
            </span>
            {l.tailFrom && <span className="mt-0.5 block text-xs font-semibold text-gold-ink">Changed from {l.tailFrom}</span>}
          </span>
          <span className="flex flex-col items-end gap-2">
            <Pill tone={p.tone}>{p.text}</Pill>
            {l.phase === 'before' && (
              <button type="button" className={smallBtn} onClick={() => setEditTail(true)}>
                Change
              </button>
            )}
          </span>
        </div>
        <div className="px-5 pb-4">
          <InboundLine leg={l} />
        </div>
      </Card>

      <TimesCard l={l} />

      {l.ron && <RonCard leg={l} onChanged={(ron) => setData({ ...data, leg: { ...l, ron } })} onError={fail} />}

      {data.conditions.length > 0 && (
        <Card title="Weather and delays">
          <Rows>
            {data.conditions.map((c) => (
              <li key={c.airport} className="px-5 py-3 text-sm">
                <span className="flex items-center justify-between gap-2">
                  <span className="font-semibold">{c.airport}</span>
                  {c.delay ? <Pill tone="todo">{c.delay}</Pill> : <span className="text-xs text-ink-soft">No delays posted</span>}
                </span>
                {(c.weather || c.wind || c.clouds) && (
                  <span className="mt-0.5 block text-xs text-ink-soft">{[c.weather, c.wind, c.clouds].filter(Boolean).join(' · ')}</span>
                )}
                {c.raw && <span className="mt-0.5 block break-all font-mono text-[10px] text-ink-soft">{c.raw}</span>}
              </li>
            ))}
          </Rows>
        </Card>
      )}

      {data.later.length > 0 && (
        <Card title="Your next legs">
          <Rows>
            {data.later.map((x) => (
              <Row
                key={x.id}
                icon={icons.plane}
                label={`${x.flight} · ${x.origin} → ${x.destination}`}
                hint={`${shortDay(x.date)} · ${x.departure}–${x.arrival}${x.tail ? ` · ${x.tail}` : ''}${x.ron && x.ron.state !== 'no' ? ` · ${ronText(x.ron)}` : ''}`}
                href={`#/flights/leg/${x.id}`}
              />
            ))}
          </Rows>
        </Card>
      )}

      <p className="mt-4 px-1 text-xs text-ink-soft">{data.data.note}</p>
      {editTail && (
        <TailSheet
          leg={l}
          onClose={() => setEditTail(false)}
          onSaved={() => {
            setEditTail(false)
            void load()
          }}
          onError={fail}
        />
      )}
    </Page>
  )
}

// ---------------------------------------------------------------- settings

export function LiveSettingsCard({ onSignedOut }: { onSignedOut: () => void }) {
  const [s, setS] = useState<LiveSettings | null>(null)
  const [code, setCode] = useState('')
  const [list, setList] = useState<string[]>([])
  const [item, setItem] = useState('')
  const [hour, setHour] = useState(20)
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
        setHour(x.ronAfterHour)
      })
      .catch(fail)
  }, [fail])

  async function save(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setSaved(false)
    try {
      await flightsApi.saveLiveSettings({ operatorCode: code.trim() || null, ronChecklist: list, ronAfterHour: hour })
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
      <h2 className="text-base font-bold">Live flight data</h2>
      <p className="mt-1 text-xs text-ink-soft">{s.data.note}</p>
      <Field label="Your airline's code (three letters)">
        <input
          className={fieldCls}
          value={code}
          onChange={(e) => setCode(e.target.value.toUpperCase().replace(/[^A-Z]/g, '').slice(0, 3))}
          placeholder="For example ABC"
          aria-describedby="code-help"
        />
      </Field>
      <p id="code-help" className="mt-2 text-xs text-ink-soft">
        The ICAO code that goes before your flight numbers. Only flight numbers, tails and airport codes are sent, from the server.
      </p>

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

      <Field label="RON likely when a day ends away from base from">
        <select className={fieldCls} value={hour} onChange={(e) => setHour(Number(e.target.value))}>
          {Array.from({ length: 24 }, (_, h) => (
            <option key={h} value={h}>
              {String(h).padStart(2, '0')}:00
            </option>
          ))}
        </select>
      </Field>
      <p className="mt-2 text-xs text-ink-soft">Used only when there's no flight data to say whether the plane stays.</p>

      <Button type="submit" disabled={busy} className="mt-4 w-full">
        {busy ? 'Saving…' : 'Save'}
      </Button>
      {saved && <p className="mt-2 text-center text-xs font-semibold text-good">Saved</p>}
      {error && <p className="mt-2 text-center text-xs text-danger">{error}</p>}
      <p className="mt-4 text-xs text-ink-soft">
        Flight data this month: {formatCents(s.data.usedCents)} of ${s.data.capDollars}. It pauses until next month once that's used.
      </p>
    </form>
  )
}
