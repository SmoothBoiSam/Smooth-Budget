import { useCallback, useEffect, useState, type FormEvent, type ReactNode } from 'react'
import { ApiError, flightsApi, type FlightLookup, type PersonalTrip } from './api'
import { ask } from './confirm'
import { shortDay } from './days'
import { icons } from './icons'
import { fieldCls, labelCls } from './pets'
import { Button, Card, ErrorNotice, Page, PageHeader, Row, Rows } from './ui'

// Personal flights (L13, DECISIONS.md 433): flights you take for yourself, by number and date. Non-rev standby keeps
// several options for one trip, and you mark the one you got on. Shown here, in the Now section as a passenger and in
// Days; never in pay or your work stats.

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

/** My Trips' personal flights: each trip with its options, the one you got on marked. */
export function PersonalFlightsCard({ onError }: { onError: (e: unknown) => void }) {
  const [trips, setTrips] = useState<PersonalTrip[] | null>(null)
  const [today] = useState(() => new Date().toISOString().slice(0, 10))
  const load = useCallback(() => flightsApi.personal().then(setTrips).catch(onError), [onError])
  useEffect(() => {
    void load()
  }, [load])

  async function choose(id: string) {
    try {
      await flightsApi.choosePersonal(id)
      await load()
    } catch (e) {
      onError(e)
    }
  }
  async function remove(id: string, ident: string) {
    if (!(await ask(`Remove ${ident}?`, { yes: 'Remove', danger: true }))) return
    try {
      await flightsApi.removePersonal(id)
      await load()
    } catch (e) {
      onError(e)
    }
  }

  return (
    <Card title="Personal flights">
      {trips && trips.length > 0 && (
        <ul className="divide-y divide-ink/[0.07]">
          {trips.map((t) => (
            <li key={t.tripId} className="px-5 py-3">
              {t.options.map((f) => (
                <div key={f.id} className="flex items-start gap-3 py-1">
                  <span className="w-7 shrink-0 pt-0.5">{icons.plane}</span>
                  <span className="min-w-0 flex-1 text-sm">
                    <span className="flex flex-wrap items-center gap-2 font-semibold">
                      {f.ident} · {f.origin} → {f.destination}
                      {t.options.length > 1 && f.chosen && (
                        <span className="rounded-full bg-good/15 px-2 py-0.5 text-[10px] font-bold text-good">{f.date <= today ? 'Got on' : 'First choice'}</span>
                      )}
                    </span>
                    <span className="block text-xs text-ink-soft">
                      {shortDay(f.date)} · {f.departure}–{f.arrival}
                      {f.miles ? ` · ${f.miles} mi` : ''}
                      {f.note ? ` · ${f.note}` : ''}
                    </span>
                    <span className="mt-1 flex gap-3 text-xs font-semibold">
                      {t.options.length > 1 && !f.chosen && (
                        <button type="button" className="text-accent" onClick={() => void choose(f.id)}>
                          I got on this one
                        </button>
                      )}
                      <button type="button" className="text-ink-soft" onClick={() => void remove(f.id, f.ident)}>
                        Remove
                      </button>
                    </span>
                  </span>
                </div>
              ))}
              <a href={`#/flights/personal/new?trip=${t.tripId}&date=${t.date}`} className="ml-10 mt-1 inline-block text-xs font-semibold text-accent">
                + Add a standby option
              </a>
            </li>
          ))}
        </ul>
      )}
      <Rows>
        <Row icon={icons.plane} label="+ Add a personal flight" hint="A flight of your own, followed live as a passenger" href="#/flights/personal/new" />
      </Rows>
    </Card>
  )
}

/** Adding a personal flight: its number and date, looked up when flight data is on, or typed in. */
export function PersonalFlightScreen({ onSignedOut }: { onSignedOut: () => void }) {
  const params = new URLSearchParams(window.location.hash.split('?')[1] ?? '')
  const tripId = params.get('trip')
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
      await flightsApi.addPersonal({ date, ident, origin, destination, departure, arrival, tripId, note: note.trim() || null })
      window.location.hash = '#/flights/trips'
    } catch (err) {
      fail(err)
    } finally {
      setBusy(false)
    }
  }

  return (
    <Page>
      <PageHeader title={tripId ? 'Standby option' : 'Personal flight'} back={{ href: '#/flights/trips', label: 'My Trips' }} />
      {error && <ErrorNotice message={error} />}
      <Card>
        <form onSubmit={(e) => void save(e)} className="space-y-4 p-5">
          <p className="text-xs text-ink-soft">
            {tripId ? 'Another flight you might get on. Mark the one you got on afterward.' : "Followed live as a passenger, and shown in Days. Never in your pay or work stats."}
          </p>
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
          {found && found.length === 0 && <p className="text-xs text-ink-soft">Not found, or flight data is off. Type the airports and times below.</p>}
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
