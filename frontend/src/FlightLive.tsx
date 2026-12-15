import { useCallback, useEffect, useState, type FormEvent, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { flightsApi, type AirportConditions, type LegLive, type LegWeather, type Rating, type ServicePlan, type ServiceSettings, type Timing } from './api'
import { clock, phaseNow, phasesOf, untilText, type PhaseId } from './legPhases'
import { saved, type PhaseSync } from './offline'
import { fieldCls } from './pets'
import { Field } from './PetsParts'
import { Button, Card, ErrorNotice, Loading, Pill, Rows, sheetCls, smallBtn, smallBtnOn } from './ui'

// The live flight's cards (Smooth Life plan 5.4, L8; DECISIONS.md 413–414): the Live / Offline badge, weather at both ends,
// turbulence along the route, the suggested service with catering, and the phase timers.

const ago = (iso: string, now: number) => {
  const m = Math.max(0, Math.round((now - Date.parse(iso)) / 60_000))
  return m < 1 ? 'just now' : m < 60 ? `${m} min ago` : `${Math.floor(m / 60)} h ago`
}

const rateText: Record<Rating, string> = { smooth: 'Smooth', light: 'Light', moderate: 'Moderate or worse' }
const rateTone = (r: Rating) => (r === 'moderate' ? ('danger' as const) : r === 'light' ? ('todo' as const) : ('good' as const))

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

export type LayerState = { radar: boolean; areas: boolean; reports: boolean }

export function WeatherLayerToggles({ value, onChange }: { value: LayerState; onChange: (v: LayerState) => void }) {
  const chip = (key: keyof LayerState, label: string) => (
    <button type="button" aria-pressed={value[key]} className={value[key] ? smallBtnOn : smallBtn} onClick={() => onChange({ ...value, [key]: !value[key] })}>
      {label}
    </button>
  )
  return (
    <div className="mt-2 flex flex-wrap items-center gap-2 px-1" role="group" aria-label="Weather on the map">
      {chip('radar', 'Radar')}
      {chip('areas', 'Turbulence areas')}
      {chip('reports', 'Pilot reports')}
      <span className="text-[11px] text-ink-soft">
        <span className="text-good">●</span> smooth <span className="text-gold-ink">●</span> light <span className="text-danger">●</span> moderate+
      </span>
    </div>
  )
}

/** Each end's weather now and when you're there, in plain English, with the raw report to check. */
export function WeatherCard({ weather, conditions, now }: { weather: LegWeather; conditions: AirportConditions[]; now: number }) {
  return (
    <Card title="Weather">
      <Rows>
        {weather.airports.map((a, i) => {
          const delay = conditions.find((c) => c.airport === a.airport)?.delay
          return (
            <li key={a.airport} className="px-5 py-3 text-sm">
              <span className="flex flex-wrap items-center justify-between gap-2">
                <span className="font-semibold">{a.airport}</span>
                <span className="flex flex-wrap gap-1.5">
                  {a.category && <Pill tone={a.category.startsWith('Good') ? 'good' : 'todo'}>{a.category}</Pill>}
                  {delay && <Pill tone="todo">{delay}</Pill>}
                </span>
              </span>
              {a.now ? (
                <span className="mt-0.5 block text-xs">
                  <span className="text-ink-soft">Now{a.observedUtc ? ` (${ago(a.observedUtc, now)})` : ''}: </span>
                  {a.now}
                </span>
              ) : (
                <span className="mt-0.5 block text-xs text-ink-soft">No report from here right now.</span>
              )}
              {a.forecast && a.forecastForUtc && (
                <span className="mt-0.5 block text-xs">
                  <span className="text-ink-soft">{i === 0 ? 'When you leave' : 'When you land'} ({clock(Date.parse(a.forecastForUtc))}): </span>
                  {a.forecast}
                </span>
              )}
              {(a.raw || a.rawForecast) && (
                <details className="mt-1">
                  <summary className="cursor-pointer text-[11px] font-semibold text-ink-soft">Raw reports</summary>
                  {a.raw && <span className="mt-1 block break-all font-mono text-[10px] text-ink-soft">{a.raw}</span>}
                  {a.rawForecast && <span className="mt-1 block break-all font-mono text-[10px] text-ink-soft">{a.rawForecast}</span>}
                </details>
              )}
            </li>
          )
        })}
      </Rows>
      <p className="px-5 pb-4 text-xs text-ink-soft">From NOAA's Aviation Weather Center. Times on your phone's clock.</p>
    </Card>
  )
}

/** Turbulence along the route: the worst of the pilot reports and advisories that touch it. */
export function TurbulenceCard({ weather, now }: { weather: LegWeather; now: number }) {
  const reports = weather.reports.filter((r) => r.onRoute && r.rating !== 'smooth').slice(0, 8)
  const areas = weather.areas.filter((a) => a.onRoute)
  return (
    <Card title="Turbulence along the route">
      <div className="px-5 pt-4">
        <p className="flex flex-wrap items-center gap-2 text-sm">
          <Pill tone={rateTone(weather.turbulence)}>{rateText[weather.turbulence]}</Pill>
          <span className="text-xs text-ink-soft">{weather.summary}</span>
        </p>
      </div>
      {(areas.length > 0 || reports.length > 0) && (
        <ul className="mt-3 divide-y divide-ink/[0.07] border-t border-ink/[0.07]">
          {areas.map((a) => (
            <li key={a.id} className="px-5 py-2.5 text-xs">
              <span className="font-semibold">{a.text}</span>
              <span className="text-ink-soft">
                {a.levels ? ` · ${a.levels}` : ''}
                {a.untilUtc ? ` · until ${clock(Date.parse(a.untilUtc))}` : ''}
              </span>
            </li>
          ))}
          {reports.map((r) => (
            <li key={`${r.lat},${r.lon},${r.seenUtc}`} className="px-5 py-2.5 text-xs">
              <span className={`font-semibold ${r.rating === 'moderate' ? 'text-danger' : 'text-gold-ink'}`}>{rateText[r.rating]}</span>
              <span className="text-ink-soft">
                {r.level ? ` at ${r.level}` : ''}
                {r.aircraft ? ` · ${r.aircraft}` : ''} · {ago(r.seenUtc, now)}
              </span>
            </li>
          ))}
        </ul>
      )}
      <p className="px-5 py-4 text-xs text-ink-soft">Pilot reports from the last 2 hours within 50 miles of the route, and current advisories.</p>
    </Card>
  )
}

function Sheet({ label, onClose, children }: { label: string; onClose: () => void; children: ReactNode }) {
  return createPortal(
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/40" onClick={onClose}>
      <div className={sheetCls} onClick={(e) => e.stopPropagation()} role="dialog" aria-label={label}>
        {children}
        <button type="button" onClick={onClose} className="mt-2 w-full py-2 text-sm font-semibold text-ink-soft">
          Cancel
        </button>
      </div>
    </div>,
    document.body,
  )
}

const choices = [
  { code: 'UA', name: 'United Express' },
  { code: 'DL', name: 'Delta Connection' },
  { code: 'AA', name: 'American Eagle' },
  { code: 'AS', name: 'Alaska' },
]

/** The suggested service for the flight, from your rules: by partner, distance and cabin, fitted to the time there is. */
export function ServiceCard({ leg, plan, onChanged, onError }: { leg: LegLive; plan: ServicePlan; onChanged: () => void; onError: (e: unknown) => void }) {
  const [sheet, setSheet] = useState<'band' | 'carrier' | null>(null)
  const [busy, setBusy] = useState(false)
  async function run(f: () => Promise<void>) {
    setBusy(true)
    try {
      await f()
      setSheet(null)
      onChanged()
    } catch (e) {
      onError(e)
    } finally {
      setBusy(false)
    }
  }
  const facts = [plan.miles ? `${plan.miles} miles` : null, plan.cruiseMinutes != null ? `about ${plan.cruiseMinutes} min of cruise` : null].filter(Boolean).join(' · ')
  return (
    <Card title="Service">
      <div className="flex items-center justify-between gap-3 px-5 pt-4 text-sm">
        <span>
          <span className="block text-xs text-ink-soft">Carrier</span>
          <span className="font-semibold">{plan.carrierName}</span>
        </span>
        <button type="button" className={smallBtn} onClick={() => setSheet('carrier')}>
          Change
        </button>
      </div>
      {plan.rulesSet && (
        <div className="mt-3 flex items-center justify-between gap-3 border-t border-ink/[0.07] px-5 pt-3 text-sm">
          <span>
            <span className="block text-xs text-ink-soft">Service</span>
            <span className="font-semibold">{plan.band ?? 'Not known'}</span>
            {facts && <span className="text-xs text-ink-soft"> · {facts}</span>}
            {plan.overridden && <span className="block text-xs font-semibold text-gold-ink">From your trip sheet</span>}
            {plan.downgraded && <span className="block text-xs font-semibold text-gold-ink">One band lower for a windy or turbulent city</span>}
          </span>
          {plan.bands.length > 0 && (
            <button type="button" className={smallBtn} onClick={() => setSheet('band')}>
              Change
            </button>
          )}
        </div>
      )}
      {plan.note && <p className="px-5 pt-3 text-xs text-ink-soft">{plan.note}</p>}
      {plan.short && <p className="px-5 pt-3 text-xs font-semibold text-gold-ink">Time is short: do the first items, and drop the ones marked below.</p>}
      {plan.turbulenceNote && plan.turbulenceFirst.length + plan.turbulenceDrop.length > 0 && (
        <div className="mx-5 mt-3 rounded-2xl bg-danger/10 px-3 py-2.5 text-xs">
          <span className="font-semibold text-danger">Rough ride: </span>
          {plan.turbulenceFirst.length > 0 && <span>First: {plan.turbulenceFirst.join(', ')}. </span>}
          {plan.turbulenceDrop.length > 0 && <span>Drop: {plan.turbulenceDrop.join(', ')}.</span>}
        </div>
      )}
      {plan.turbulenceNote && plan.turbulenceFirst.length + plan.turbulenceDrop.length === 0 && <p className="px-5 pt-3 text-xs text-gold-ink">{plan.turbulenceNote}</p>}
      {plan.cabins.map((c) => (
        <div key={c.cabin} className="mt-3 border-t border-ink/[0.07] px-5 pt-3">
          <p className="flex items-center justify-between gap-2 text-sm">
            <span className="font-semibold">{c.title}</span>
            {c.reference && <span className="text-[11px] text-ink-soft">{c.reference}</span>}
          </p>
          <ul className="mt-1 space-y-0.5 text-xs">
            {c.items.map((i) => (
              <li key={i.name} className="flex justify-between gap-2">
                <span>
                  {i.name}
                  {i.priority > 1 && <span className="text-ink-soft"> (if time)</span>}
                </span>
                {i.minutes > 0 && <span className="tabular-nums text-ink-soft">{i.minutes} min</span>}
              </li>
            ))}
          </ul>
          {c.dropped.length > 0 && <p className="mt-1 text-xs text-gold-ink">Drop for time: {c.dropped.join(', ')}</p>}
          {c.steps.length > 0 && (
            <ol className="mt-1.5 list-decimal space-y-0.5 pl-4 text-xs text-ink-soft">
              {c.steps.map((s) => (
                <li key={s}>{s}</li>
              ))}
            </ol>
          )}
        </div>
      ))}
      {plan.catering && (
        <div className="mt-3 border-t border-ink/[0.07] px-5 pt-3 text-xs">
          <span className="font-semibold">{plan.catering.text}</span>
          {plan.catering.reference && <span className="text-ink-soft"> ({plan.catering.reference})</span>}
          {plan.catering.reminder && plan.catering.provides !== 'none' && <span className="mt-0.5 block text-ink-soft">{plan.catering.reminder}</span>}
        </div>
      )}
      <p className="px-5 py-4 text-xs text-ink-soft">
        A suggestion{plan.revision ? ` from your rules (${plan.revision}${plan.reference ? `, ${plan.reference}` : ''})` : ''}. Company procedures and the captain's calls come first.
      </p>
      {sheet === 'band' && (
        <Sheet label="Service for this flight" onClose={() => setSheet(null)}>
          <h2 className="text-lg font-bold">Service for this flight</h2>
          <p className="mt-1 text-sm text-ink-soft">If your trip sheet shows a different service, pick it here.</p>
          <div className="mt-3 flex flex-col gap-2">
            {plan.bands.map((b) => (
              <button key={b} type="button" disabled={busy} className={b === plan.band && plan.overridden ? smallBtnOn : smallBtn} onClick={() => void run(() => flightsApi.setService(leg.id, b))}>
                {b}
              </button>
            ))}
            {plan.overridden && (
              <button type="button" disabled={busy} className={smallBtn} onClick={() => void run(() => flightsApi.setService(leg.id, null))}>
                Use the one the distance gives
              </button>
            )}
          </div>
        </Sheet>
      )}
      {sheet === 'carrier' && (
        <Sheet label="Carrier for this flight number" onClose={() => setSheet(null)}>
          <h2 className="text-lg font-bold">Carrier for {leg.flight}</h2>
          <p className="mt-1 text-sm text-ink-soft">Remembered for this flight number, next month's schedule too.</p>
          <div className="mt-3 flex flex-col gap-2">
            {choices.map((c) => (
              <button
                key={c.code}
                type="button"
                disabled={busy}
                className={c.code === plan.carrier ? smallBtnOn : smallBtn}
                onClick={() => void run(() => flightsApi.setCarrier(leg.flight, c.code))}
              >
                {c.name}
              </button>
            ))}
            {plan.carrier !== 'UA' && (
              <button type="button" disabled={busy} className={smallBtn} onClick={() => void run(() => flightsApi.setCarrier(leg.flight, null))}>
                Back to United Express
              </button>
            )}
          </div>
        </Sheet>
      )}
    </Card>
  )
}

/** What you should be doing now, and when the next phase starts; tap to sync when there are no live times. */
export function PhaseCard({ leg, timing, plan, now, live }: { leg: LegLive; timing: Timing; plan: ServicePlan; now: number; live: boolean }) {
  // The page keys this card by the leg, so another leg starts from its own taps.
  const [sync, setSync] = useState<PhaseSync>(() => saved.sync(leg.id))
  const keep = (s: PhaseSync) => {
    setSync(s)
    saved.setSync(leg.id, s)
  }
  if (leg.cancelled) return null
  const phases = phasesOf(leg, timing, sync)
  const cur = phaseNow(phases, now)
  const ron = leg.ron && leg.ron.state !== 'no' ? leg.ron : null
  const catering = plan.catering && plan.catering.provides !== 'none'
  const text = (id: PhaseId) => plan.phases[id] ?? ''
  const nextOf = (id: PhaseId) => phases[phases.findIndex((p) => p.id === id) + 1]
  const canPush = leg.times.outKind !== 'actual' && !sync.pushed && (cur === 'before' || (typeof cur !== 'string' && ['boarding', 'doors', 'taxiOut'].includes(cur.id)))
  const canAir = leg.times.offKind !== 'actual' && !sync.airborne && typeof cur !== 'string' && ['doors', 'taxiOut', 'climb'].includes(cur.id)
  return (
    <Card title="Phases">
      <div className="px-5 pt-4">
        {cur === 'before' ? (
          <p className="text-sm">
            <span className="font-semibold">Boarding in {untilText(phases[0].start - now)}</span>
            <span className="text-ink-soft"> · at {clock(phases[0].start)}</span>
          </p>
        ) : cur === 'done' ? (
          <p className="text-sm font-semibold">At the gate.</p>
        ) : (
          <>
            <p className="flex flex-wrap items-baseline justify-between gap-2">
              <span className="text-lg font-bold">{cur.title}</span>
              {nextOf(cur.id) && (
                <span className="text-xs text-ink-soft">
                  {nextOf(cur.id).title} in <span className="font-semibold tabular-nums text-ink">{untilText(nextOf(cur.id).start - now)}</span>
                </span>
              )}
            </p>
            <p className="mt-1 text-sm">{text(cur.id)}</p>
            {cur.id === 'service' && plan.cabins.length > 0 && (
              <p className="mt-1 text-xs text-ink-soft">
                {untilText(cur.end - now)} left: {plan.cabins.map((c) => `${c.title.toLowerCase()} ${c.items.map((i) => i.name.toLowerCase()).join(', ')}`).join('; ')}.
              </p>
            )}
            {cur.id === 'descent' && ron && (
              <div className="mt-2 rounded-2xl bg-gold/15 px-3 py-2.5 text-xs">
                <span className="font-semibold text-gold-ink">{ron.state === 'yes' ? 'The plane stays the night: ' : 'RON likely: '}</span>
                {ron.checklist.filter((c) => !ron.checked.includes(c)).join(', ') || 'checklist done'}.
              </div>
            )}
            {cur.id === 'descent' && catering && <p className="mt-2 text-xs font-semibold">Get the galley ready for the caterers at {leg.destination}.</p>}
          </>
        )}
        {(canPush || canAir || sync.pushed || sync.airborne) && (
          <div className="mt-3 flex flex-wrap gap-2">
            {canPush && (
              <button type="button" className={smallBtn} onClick={() => keep({ ...sync, pushed: Date.now() })}>
                Pushed back
              </button>
            )}
            {canAir && (
              <button type="button" className={smallBtn} onClick={() => keep({ ...sync, airborne: Date.now() })}>
                Airborne
              </button>
            )}
            {(sync.pushed || sync.airborne) && (
              <button type="button" className={smallBtn} onClick={() => keep({})}>
                Undo my taps
              </button>
            )}
          </div>
        )}
      </div>
      <ol className="mt-3 divide-y divide-ink/[0.07] border-t border-ink/[0.07]">
        {phases
          .filter((p) => p.end > p.start)
          .map((p) => (
            <li key={p.id} className={`flex justify-between gap-2 px-5 py-2 text-xs ${typeof cur !== 'string' && cur.id === p.id ? 'bg-primary/10 font-semibold' : now >= p.end ? 'text-ink-soft' : ''}`}>
              <span>{p.title}</span>
              <span className="tabular-nums">
                {clock(p.start)}–{clock(p.end)}
              </span>
            </li>
          ))}
      </ol>
      <p className="px-5 py-4 text-xs text-ink-soft">
        {live && (leg.times.outKind === 'actual' || leg.times.onKind) ? 'Following the real times and the expected landing. ' : 'From the schedule and your settings; tap when you push back or take off and the rest moves. '}
        Times on your phone's clock.
      </p>
    </Card>
  )
}

// ---------------------------------------------------------------- settings

/** Flights settings: your private service rules file, the phase timers, and the flight numbers you gave another carrier. */
export function ServiceSettingsCard({ onError }: { onError: (e: unknown) => void }) {
  const [s, setS] = useState<ServiceSettings | null>(null)
  const [t, setT] = useState<Timing | null>(null)
  const [msg, setMsg] = useState<string | null>(null)
  const [problem, setProblem] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const load = useCallback(
    () =>
      flightsApi
        .serviceSettings()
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

  if (!s || !t) return problem ? <ErrorNotice message={problem} /> : <Loading label="Loading service settings" />
  const num = (key: keyof Timing, label: string) => (
    <Field label={label}>
      <input className={fieldCls} type="number" inputMode="numeric" min={0} max={120} value={t[key]} onChange={(e) => setT({ ...t, [key]: Math.max(0, Math.min(120, Number(e.target.value) || 0)) })} />
    </Field>
  )
  return (
    <section className="neu mt-6 rounded-3xl p-5">
      <h2 className="text-base font-bold">Service and phase timers</h2>
      <p className="mt-1 text-xs text-ink-soft">
        {s.rules
          ? `Your rules: ${s.rules.source ?? 'rules file'}, ${s.rules.revision}${s.rules.revisionDate ? ` (${s.rules.revisionDate})` : ''}, for ${s.rules.partners.join(', ')}. Loaded ${new Date(s.rules.loadedUtc).toLocaleDateString()}.`
          : 'No service rules yet. Load your private rules file (built from your service manual) to see the suggested service on each flight.'}
      </p>
      <div className="mt-3 flex flex-wrap gap-2">
        <label className={`${smallBtn} cursor-pointer`}>
          {s.rules ? 'Load a newer file' : 'Load rules file'}
          <input
            type="file"
            accept="application/json,.json"
            className="sr-only"
            disabled={busy}
            onChange={(e) => {
              const file = e.target.files?.[0]
              e.target.value = ''
              if (file) void run(async () => flightsApi.saveRules(await file.text()), 'Rules loaded')
            }}
          />
        </label>
        {s.rules && (
          <button type="button" className={smallBtn} disabled={busy} onClick={() => void run(() => flightsApi.removeRules(), 'Rules removed')}>
            Remove
          </button>
        )}
      </div>
      <p className="mt-2 text-xs text-ink-soft">The file stays in this account only. It's never shared or added to the app's code.</p>

      <form
        onSubmit={(e: FormEvent) => {
          e.preventDefault()
          void run(() => flightsApi.saveServiceSettings(t), 'Saved')
        }}
      >
        <div className="mt-2 grid grid-cols-2 gap-x-3">
          {num('boarding', 'Boarding starts (min before)')}
          {num('taxiOut', 'Taxi out (min)')}
          {num('climb', 'Climb (min)')}
          {num('descent', 'Descent (min)')}
          {num('taxiIn', 'Taxi in (min)')}
        </div>
        <Button type="submit" disabled={busy} className="mt-4 w-full">
          {busy ? 'Saving…' : 'Save timers'}
        </Button>
      </form>

      <div className="mt-5">
        <h3 className="text-sm font-bold">Carriers</h3>
        <p className="mt-1 text-xs text-ink-soft">Every flight is United Express unless you change it on the flight's screen.</p>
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
      </div>
      {msg && <p className="mt-3 text-center text-xs font-semibold text-good">{msg}</p>}
      {problem && <p className="mt-3 text-center text-xs text-danger">{problem}</p>}
    </section>
  )
}
