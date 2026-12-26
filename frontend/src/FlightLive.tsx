import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { flightsApi, type LegLive, type PhaseSettings, type PlanePosition, type Timing } from './api'
import { clock, countdown, liveFlight, STEP } from './legPhases'
import { fieldCls } from './pets'
import { Field } from './PetsParts'
import { Button, ErrorNotice, Loading, Section, smallBtn } from './ui'

// The live flight's cards (Smooth Life plan 5.4, L8; DECISIONS.md 413, 440, 443): the Live / Offline badge and the phase of
// flight with a countdown to the next. The app plans no service.

const ago = (iso: string, now: number) => {
  const m = Math.max(0, Math.round((now - Date.parse(iso)) / 60_000))
  return m < 1 ? 'just now' : m < 60 ? `${m} min ago` : `${Math.floor(m / 60)} h ago`
}


/** "Live (updated just now)" or "Offline: from 08:12". */
export function LiveBadge({ live, savedUtc, now }: { live: boolean; savedUtc: string | null; now: number }) {
  if (!savedUtc) return null
  return live ? (
    <span className="inline-flex items-center gap-1.5 rounded-full bg-good/15 px-2.5 py-0.5 text-[11px] font-bold text-good">
      <span aria-hidden className="size-1.5 animate-pulse rounded-full bg-good" />
      Live · updated {ago(savedUtc, now)}
    </span>
  ) : (
    <span className="inline-flex items-center gap-1.5 rounded-full bg-ink/[0.08] px-2.5 py-0.5 text-[11px] font-bold text-ink-soft">
      Offline: from {clock(Date.parse(savedUtc))}
    </span>
  )
}

/**
 * The phase of flight (L13, DECISIONS.md 440, 443): where the flight is now, big, and a countdown to the next phase, from the
 * live plane when the feed sees it, else the timers. Only live data moves it.
 */
export function PhaseCard({
  leg,
  timing,
  now,
  pos,
  cruiseFeet,
  assume = false,
}: {
  leg: LegLive
  timing: Timing
  now: number
  pos: PlanePosition | null
  cruiseFeet: number | null
  /** Offline or not updated yet: the clock moves the phase on (DECISIONS.md 465). */
  assume?: boolean
}) {
  if (leg.cancelled) return null
  const f = liveFlight(leg, timing, pos, now, cruiseFeet, assume)
  const cur = f.step
  const title = cur === 'before' ? 'Before departure' : cur === 'done' ? 'At the gate' : STEP[cur].title
  return (
    <Section title="Flight Phase">
      <div className="flex items-start justify-between gap-4">
        <span className="min-w-0">
          <span className="block text-xs text-ink-soft">Now</span>
          <span className="block text-2xl font-bold leading-tight">{title}</span>
        </span>
        {f.next && (
          <span className="shrink-0 text-right">
            <span className="block text-xs text-ink-soft">{f.next.title}</span>
            <span className="block text-2xl font-bold tabular-nums leading-tight">{countdown(f.next.at - now)}</span>
          </span>
        )}
      </div>
      {/* Until takeoff, where the taxi, climb and descent times come from (DECISIONS.md 471). */}
      {timing.why && (cur === 'before' || cur === 'taxiOut') && <p className="mt-2 text-xs text-ink-soft">{timing.why}</p>}
    </Section>
  )
}

// ---------------------------------------------------------------- settings

/**
 * Flights settings (L8, DECISIONS.md 443, 471): taxi times for when no data says, and the flight numbers you fly for another
 * carrier. Every flight is United Express otherwise; the carrier sets the airline code in the flight page's title.
 */
export function PhaseSettingsCard({ onError }: { onError: (e: unknown) => void }) {
  const [s, setS] = useState<PhaseSettings | null>(null)
  const [t, setT] = useState<Timing | null>(null)
  const [flight, setFlight] = useState('')
  const [carrier, setCarrier] = useState('DL')
  const [msg, setMsg] = useState<string | null>(null)
  const [problem, setProblem] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const load = useCallback(
    () =>
      flightsApi
        .phaseSettings()
        .then((x) => {
          setS(x)
          setT(x.timing)
        })
        .catch(onError),
    [onError],
  )
  useEffect(() => {
    void load()
  }, [load])

  async function run(f: () => Promise<void>, done: string) {
    setBusy(true)
    setMsg(null)
    setProblem(null)
    try {
      await f()
      await load()
      setMsg(done)
    } catch (e) {
      if (e instanceof Error) setProblem(e.message)
      else onError(e)
    } finally {
      setBusy(false)
    }
  }

  if (!s || !t) return problem ? <ErrorNotice message={problem} /> : <Loading label="Loading phase settings" />
  const num = (key: 'taxiOut' | 'taxiIn', label: string) => (
    <Field label={label}>
      <input className={fieldCls} type="number" inputMode="numeric" min={0} max={120} value={t[key]} onChange={(e) => setT({ ...t, [key]: Math.max(0, Math.min(120, Number(e.target.value) || 0)) })} />
    </Field>
  )
  return (
    <section className="neu mt-6 rounded-3xl p-5">
      <h2 className="text-base font-bold">Taxi Times</h2>
      <p className="mt-1 text-xs text-ink-soft">
        Used only for an airport with no data: each flight's taxi times come from your flights there or the airport's usual for the time of day, and climb and
        descent from the altitude.
      </p>
      <form
        onSubmit={(e: FormEvent) => {
          e.preventDefault()
          void run(() => flightsApi.savePhaseSettings({ taxiOut: t.taxiOut, taxiIn: t.taxiIn }), 'Saved')
        }}
      >
        <div className="mt-2 grid grid-cols-2 gap-x-3">
          {num('taxiOut', 'Taxi out (min)')}
          {num('taxiIn', 'Taxi in (min)')}
        </div>
        <Button type="submit" disabled={busy} className="mt-4 w-full">
          {busy ? 'Saving…' : 'Save Taxi Times'}
        </Button>
      </form>

      <div className="mt-5">
        <h3 className="text-sm font-bold">Carriers</h3>
        <p className="mt-1 text-xs text-ink-soft">Every other flight is United Express.</p>
        {s.carriers.length > 0 && (
          <ul className="mt-2 space-y-2">
            {s.carriers.map((c) => (
              <li key={c.flight} className="flex items-center justify-between gap-2 rounded-2xl bg-ink/[0.04] px-3 py-2 text-sm">
                <span>
                  <span className="font-semibold">{c.flight}</span> · {c.name}
                </span>
                <button type="button" className="text-xs font-semibold text-ink-soft" disabled={busy} onClick={() => void run(() => flightsApi.setCarrier(c.flight, null), 'Reset')}>
                  Back to United Express
                </button>
              </li>
            ))}
          </ul>
        )}
        <form
          className="mt-2 flex items-end gap-2"
          onSubmit={(e: FormEvent) => {
            e.preventDefault()
            if (flight.trim()) void run(() => flightsApi.setCarrier(flight.trim(), carrier), 'Added').then(() => setFlight(''))
          }}
        >
          <div className="min-w-0 flex-1">
          <Field label="Flight number">
            <input className={fieldCls} inputMode="numeric" value={flight} onChange={(e) => setFlight(e.target.value)} placeholder="5501" />
          </Field>
          </div>
          <div className="min-w-0 flex-1">
          <Field label="Carrier">
            <select className={fieldCls} value={carrier} onChange={(e) => setCarrier(e.target.value)}>
              {s.choices
                .filter((c) => c.code !== 'UA')
                .map((c) => (
                  <option key={c.code} value={c.code}>
                    {c.name}
                  </option>
                ))}
            </select>
          </Field>
          </div>
          <button type="submit" className={smallBtn} disabled={busy || !flight.trim()}>
            Add
          </button>
        </form>
      </div>
      {msg && <p className="mt-3 text-center text-xs font-semibold text-good">{msg}</p>}
      {problem && <p className="mt-3 text-center text-xs text-danger">{problem}</p>}
    </section>
  )
}
