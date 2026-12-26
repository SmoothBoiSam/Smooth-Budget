import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { createPortal } from 'react-dom'
import { flightsApi, type FoundFlight, type LegLive } from './api'
import { shortDay } from './days'
import { flightCode } from './flightCode'
import { icons } from './icons'
import { fieldCls, labelCls } from './pets'
import { Button, ErrorNotice, Page, PageHeader, Row, Rows, Section, sheetCls } from './ui'

// Flight Search (DECISIONS.md 455): any airline's flight by its code, number and date. A flight found opens its own page,
// with the same live times, map and ride graph as yours, and a + to add it to your flights or track it. Flights you
// track are listed in My Flights.

const message = (e: unknown) => (e instanceof Error ? e.message : 'Something went wrong.')
const FLIGHTS_BACK = { href: '#/flights', label: 'Flights' }

/** Today on the phone, as 2026-12-21. */
function today() {
  const d = new Date()
  return `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`
}

export function FlightSearchScreen() {
  const [carrier, setCarrier] = useState('')
  const [number, setNumber] = useState('')
  const [date, setDate] = useState(today)
  const [found, setFound] = useState<FoundFlight[] | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  async function search(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    setFound(null)
    try {
      const r = await flightsApi.searchFlights(carrier.trim(), number.trim(), date)
      // One flight: straight to it. More (the same number on two legs that day): pick one.
      if (r.flights.length === 1) window.location.hash = `#/flights/leg/${r.flights[0].id}`
      else setFound(r.flights)
    } catch (err) {
      setError(message(err))
    } finally {
      setBusy(false)
    }
  }

  return (
    <Page>
      <PageHeader title="Flight Search" back={FLIGHTS_BACK} />
      <form onSubmit={search} className="neu mt-6 rounded-3xl p-5">
        <div className="grid grid-cols-2 gap-3">
          <label className="block">
            <span className={labelCls}>Airline Code</span>
            <input
              className={fieldCls}
              value={carrier}
              onChange={(e) => setCarrier(e.target.value.toUpperCase().replace(/[^A-Z0-9]/g, '').slice(0, 3))}
              placeholder="UA"
              autoCapitalize="characters"
              autoComplete="off"
              aria-label="Airline code"
            />
          </label>
          <label className="block">
            <span className={labelCls}>Flight Number</span>
            <input
              className={fieldCls}
              inputMode="numeric"
              value={number}
              onChange={(e) => setNumber(e.target.value.toUpperCase().replace(/[^0-9A-Z]/g, '').slice(0, 5))}
              placeholder="1234"
              autoComplete="off"
              aria-label="Flight number"
            />
          </label>
        </div>
        <label className="mt-4 block">
          <span className={labelCls}>Date</span>
          <input className={fieldCls} type="date" value={date} onChange={(e) => setDate(e.target.value)} aria-label="Date" />
        </label>
        <Button type="submit" disabled={busy || !carrier || !number || !date} className="mt-4 w-full">
          {busy ? 'Searching…' : 'Search'}
        </Button>
      </form>
      {error && <ErrorNotice message={error} />}
      {found && found.length > 1 && (
        <Section title="Which One">
          <div className="neu overflow-hidden rounded-3xl">
            <Rows>
              {found.map((f) => (
                <Row key={f.id} icon={icons.plane} label={`${flightCode(f.flight)} · ${f.origin} → ${f.destination}`} hint={`${shortDay(f.date)} · ${f.departure}–${f.arrival}`} href={`#/flights/leg/${f.id}`} />
              ))}
            </Rows>
          </div>
        </Section>
      )}
      <p className="mt-6 px-1 text-xs text-ink-soft">
        Can't find it?{' '}
        <a href="#/flights/personal/new" className="font-semibold text-accent">
          Add it by hand
        </a>
      </p>
    </Page>
  )
}

/**
 * The bubble at the top right of a flight you found by search (DECISIONS.md 455): + to add it to your flights or track it;
 * once you have, × to take it out or stop tracking. A personal flight you added by hand has the × too (DECISIONS.md 467),
 * and its page goes with it, back to My Flights.
 */
export function WatchBubble({ leg, onChanged }: { leg: LegLive; onChanged: () => void }) {
  const [open, setOpen] = useState(false)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)
  if (!leg.watch && !leg.personal) return null
  const plus = leg.watch === 'search'
  const byHand = !leg.watch

  async function act(action: 'add' | 'remove' | 'track' | 'untrack') {
    setBusy(true)
    setError(null)
    try {
      await flightsApi.watchFlight(leg.id, action)
      setOpen(false)
      if (byHand) window.location.hash = '#/flights/trips'
      else onChanged()
    } catch (e) {
      setError(message(e))
    } finally {
      setBusy(false)
    }
  }

  const options: { label: string; action: 'add' | 'remove' | 'track' | 'untrack'; danger?: boolean }[] =
    leg.watch === 'search'
      ? [
          { label: 'Add to My Flights', action: 'add' },
          { label: 'Track This Flight', action: 'track' },
        ]
      : leg.watch === 'track'
        ? [{ label: 'Stop Tracking', action: 'untrack', danger: true }]
        : [{ label: 'Remove From My Flights', action: 'remove', danger: true }]

  return (
    <>
      <button
        type="button"
        onClick={() => setOpen(true)}
        aria-label={plus ? 'Add or track this flight' : leg.watch === 'track' ? 'Stop tracking this flight' : 'Remove from your flights'}
        className="neu-sm absolute top-0 right-0 grid size-10 place-items-center rounded-full text-ink-soft"
      >
        <svg viewBox="0 0 24 24" className="size-5" fill="none" stroke="currentColor" strokeWidth={2.2} strokeLinecap="round" aria-hidden>
          {plus ? <path d="M12 5v14M5 12h14" /> : <path d="M6 6l12 12M18 6 6 18" />}
        </svg>
      </button>
      {open &&
        createPortal(
          <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/40" onClick={() => setOpen(false)}>
            <div className={sheetCls} onClick={(e) => e.stopPropagation()} role="dialog" aria-label={`Flight ${flightCode(leg.flight, leg.carrier)}`}>
              <h2 className="text-lg font-bold">Flight {flightCode(leg.flight, leg.carrier)}</h2>
              <div className="mt-4 grid gap-2">
                {options.map((o) => (
                  <Button key={o.action} disabled={busy} kind={o.danger ? 'secondary' : 'primary'} className={o.danger ? 'text-danger' : ''} onClick={() => void act(o.action)}>
                    {o.label}
                  </Button>
                ))}
                <button type="button" className="mt-1 py-2 text-sm font-semibold text-ink-soft" onClick={() => setOpen(false)}>
                  Cancel
                </button>
              </div>
              {error && <p className="mt-2 text-center text-xs font-semibold text-danger">{error}</p>}
            </div>
          </div>,
          document.body,
        )}
    </>
  )
}

/** My Flights' Tracking section: flights you track but aren't on, soonest first. */
export function TrackingSection({ onError }: { onError: (e: unknown) => void }) {
  const [list, setList] = useState<LegLive[] | null>(null)
  const load = useCallback(() => flightsApi.tracked().then(setList).catch(onError), [onError])
  useEffect(() => {
    void load()
  }, [load])
  const status = (l: LegLive) =>
    l.cancelled ? 'Cancelled' : l.phase === 'in' ? 'Arrived' : l.phase === 'air' ? 'In the air' : l.phase === 'landed' ? 'Landed' : l.phase === 'out' ? 'Left the gate' : l.delayMinutes && l.delayMinutes >= 5 ? `${l.delayMinutes} min late` : null
  return (
    <Section title="Tracking">
      {list && list.length === 0 && <p className="text-sm text-ink-soft">Flights you track from Flight Search show here.</p>}
      {list && list.length > 0 && (
        <div className="neu overflow-hidden rounded-3xl">
          <Rows>
            {list.map((l) => (
              <Row
                key={l.id}
                icon={icons.plane}
                label={`${flightCode(l.flight, l.carrier)} · ${l.origin} → ${l.destination}`}
                hint={[shortDay(l.date), `${l.departure}–${l.arrival}`, status(l)].filter(Boolean).join(' · ')}
                href={`#/flights/leg/${l.id}`}
              />
            ))}
          </Rows>
        </div>
      )}
    </Section>
  )
}
