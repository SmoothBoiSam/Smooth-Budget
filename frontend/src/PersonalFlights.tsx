import { useCallback, useEffect, useState, type FormEvent, type ReactNode } from 'react'
import { ApiError, flightsApi, type FlightLookup, type PersonalFlight } from './api'
import { shortDay } from './days'
import { icons } from './icons'
import { fieldCls, labelCls } from './pets'
import { Button, Card, ErrorNotice, Page, PageHeader, Row, Rows, Section } from './ui'

// Personal flights (L13, DECISIONS.md 433): flights you take for yourself, by number and date. Shown here, in the Now
// section as a passenger and in Days; never in pay or your work stats.

const message = (e: unknown) => (e instanceof Error ? e.message : 'Something went wrong.')

/** A labelled field with no top margin, so two side by side line up. */
function Field({ label, children }: { label: string; children: ReactNode }) {
  return (
    <label className="block">
      <span className={labelCls}>{label}</span>
      {children}
    </label>
  )
}

/**
 * My Flights' Flights section (DECISIONS.md 455, 467): your flights that aren't part of a work trip, soonest first. A tap
 * opens the flight's page, where it can be removed. Added from Flight Search (or by hand from there).
 */
export function PersonalFlightsSection({ onError }: { onError: (e: unknown) => void }) {
  const [list, setList] = useState<PersonalFlight[] | null>(null)
  const load = useCallback(() => flightsApi.personal().then(setList).catch(onError), [onError])
  useEffect(() => {
    void load()
  }, [load])

  return (
    <Section title="Flights">
      {list && list.length === 0 && <p className="text-sm text-ink-soft">Flights you add from Flight Search show here.</p>}
      {list && list.length > 0 && (
        <div className="neu overflow-hidden rounded-3xl">
          <Rows>
            {list.map((f) => (
              <Row
                key={f.id}
                icon={icons.plane}
                label={`${f.ident} · ${f.origin} → ${f.destination}`}
                hint={[shortDay(f.date), `${f.departure}–${f.arrival}`, f.miles ? `${f.miles} mi` : null, f.note].filter(Boolean).join(' · ')}
                href={`#/flights/leg/${f.legId}`}
              />
            ))}
          </Rows>
        </div>
      )}
    </Section>
  )
}

/** Adding a personal flight: its number and date, looked up when flight data is on, or typed in. */
export function PersonalFlightScreen({ onSignedOut }: { onSignedOut: () => void }) {
  const params = new URLSearchParams(window.location.hash.split('?')[1] ?? '')
  const [ident, setIdent] = useState('')
  const [date, setDate] = useState(() => params.get('date') ?? new Date().toISOString().slice(0, 10))
  const [origin, setOrigin] = useState('')
  const [destination, setDestination] = useState('')
  const [departure, setDeparture] = useState('')
  const [arrival, setArrival] = useState('')
  const [note, setNote] = useState('')
  const [found, setFound] = useState<FlightLookup[] | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  function fail(e: unknown) {
    if (e instanceof ApiError && e.status === 401) return onSignedOut()
    setError(message(e))
  }
  function fill(f: FlightLookup) {
    setOrigin(f.origin)
    setDestination(f.destination)
    setDeparture(f.departure)
    setArrival(f.arrival)
  }
  async function lookup() {
    setBusy(true)
    setError(null)
    try {
      const list = await flightsApi.lookupFlight(ident, date)
      setFound(list)
      if (list.length === 1) fill(list[0])
    } catch (e) {
      fail(e)
    } finally {
      setBusy(false)
    }
  }
  async function save(e: FormEvent) {
    e.preventDefault()
    setBusy(true)
    setError(null)
    try {
      await flightsApi.addPersonal({ date, ident, origin, destination, departure, arrival, note: note.trim() || null })
      window.location.hash = '#/flights/trips'
    } catch (err) {
      fail(err)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Page>
      <PageHeader title="Personal Flight" back={{ href: '#/flights/search', label: 'Flight Search' }} />
      {error && <ErrorNotice message={error} />}
      <Card>
        <form onSubmit={(e) => void save(e)} className="space-y-4 p-5">
          <p className="text-xs text-ink-soft">Followed live, never in your pay.</p>
          <div className="grid grid-cols-2 gap-3">
            <Field label="Flight">
              <input required value={ident} onChange={(e) => setIdent(e.target.value)} placeholder="UA1234" autoCapitalize="characters" className={fieldCls} />
            </Field>
            <Field label="Date">
              <input required type="date" value={date} onChange={(e) => setDate(e.target.value)} className={fieldCls} />
            </Field>
          </div>
          <button type="button" disabled={busy || !ident} onClick={() => void lookup()} className="text-sm font-semibold text-accent disabled:opacity-50">
            Look it up
          </button>
          {found && found.length === 0 && <p className="text-xs text-ink-soft">Not found. Type the airports and times below.</p>}
          {found && found.length > 1 && (
            <div className="flex flex-wrap gap-2">
              {found.map((f) => (
                <button key={`${f.origin}${f.departure}`} type="button" onClick={() => fill(f)} className="rounded-full bg-ink/[0.06] px-3 py-1 text-xs font-semibold">
                  {f.origin} → {f.destination} · {f.departure}
                </button>
              ))}
            </div>
          )}
          <div className="grid grid-cols-2 gap-3">
            <Field label="From">
              <input required value={origin} onChange={(e) => setOrigin(e.target.value.toUpperCase())} placeholder="DEN" maxLength={4} className={fieldCls} />
            </Field>
            <Field label="To">
              <input required value={destination} onChange={(e) => setDestination(e.target.value.toUpperCase())} placeholder="LAX" maxLength={4} className={fieldCls} />
            </Field>
            <Field label="Departs (local)">
              <input required type="time" value={departure} onChange={(e) => setDeparture(e.target.value)} className={fieldCls} />
            </Field>
            <Field label="Arrives (local)">
              <input required type="time" value={arrival} onChange={(e) => setArrival(e.target.value)} className={fieldCls} />
            </Field>
          </div>
          <Field label="Note (optional)">
            <input value={note} onChange={(e) => setNote(e.target.value)} maxLength={200} placeholder="Non-rev, seats open" className={fieldCls} />
          </Field>
          <Button type="submit" disabled={busy}>
            Save
          </Button>
        </form>
      </Card>
    </Page>
  )
}
