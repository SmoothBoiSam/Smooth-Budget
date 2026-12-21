import { useCallback, useEffect, useState, type FormEvent } from 'react'
import { flightsApi, type CommutePlan, type CommuteSettings, type CommuteTrain } from './api'
import { shortDay } from './days'
import { fieldCls } from './pets'
import { Field } from './PetsParts'
import { Button, Card, ErrorNotice, Loading } from './ui'

// The commute planner (plan 5.4, L10, DECISIONS.md 416): your station and minutes, and the train for each trip.

/** "On time" in green, late in gold; nothing from the schedule alone. */
function Status({ t }: { t: CommuteTrain }) {
  if (!t.status) return null
  return <span className={`font-semibold ${t.status === 'On time' ? 'text-good' : 'text-gold-ink'}`}> · {t.status}</span>
}

/** "Leave by 05:42 · Catch the 05:58 A Line at Bravo Station", for Flights home and the next flight. */
export function CommuteLine({ plan, className = '' }: { plan: CommutePlan; className?: string }) {
  const o = plan.out
  if (!o) return null
  return (
    <span className={`block text-sm ${className}`}>
      <span className="font-semibold text-gold-ink">Leave by {o.leaveBy}</span>
      <span className="text-ink-soft">
        {' '}
        · Catch the {o.train.departs} {o.train.route} at {plan.station}
      </span>
      <Status t={o.train} />
      {o.change && <span className="mt-0.5 block text-xs font-semibold text-gold-ink">{o.change}</span>}
    </span>
  )
}

/**
 * A trip's commute, one way (L13, DECISIONS.md 441): "out" at the top of the trip (when to leave home, which train, the
 * backup), "home" after its last flight (the train home). The trip page shows each where it falls in the trip.
 */
export function CommuteCard({ year, month, tripKey, part }: { year: number; month: number; tripKey: string; part: 'out' | 'home' }) {
  const [plan, setPlan] = useState<CommutePlan | null | undefined>(undefined)
  useEffect(() => {
    flightsApi
      .tripCommute(year, month, tripKey)
      .then((p) => setPlan(p ?? null))
      .catch(() => setPlan(null))
  }, [year, month, tripKey])
  if (!plan) return null
  const o = plan.out
  const h = plan.home
  if (part === 'out' && !o && !plan.note) return null
  if (part === 'home' && !h) return null
  return (
    <Card title={part === 'out' ? 'Commute' : 'Commute home'}>
      {part === 'out' ? (
        <div className="px-5 py-4">
          {o ? (
            <>
              <p className="text-xs text-ink-soft">{shortDay(o.date)}</p>
              <p className="text-lg font-bold text-gold-ink">Leave home by {o.leaveBy}</p>
              <p className="text-sm">
                Take the <b>{o.train.departs}</b> {o.train.route} from {plan.station}
                <Status t={o.train} />
              </p>
              {o.change && <p className="mt-2 rounded-2xl bg-gold/20 px-3 py-2 text-xs font-semibold text-gold-ink">{o.change}</p>}
              {o.backup && <p className="mt-1 text-xs text-ink-soft">Backup: the {o.backup.departs}</p>}
            </>
          ) : (
            <p className="text-sm text-ink-soft">{plan.note}</p>
          )}
        </div>
      ) : (
        h && (
          <div className="px-5 py-4">
            <p className="text-xs text-ink-soft">
              {shortDay(h.date)} · released {h.release}
            </p>
            <p className="text-lg font-bold">Train home at {h.train.departs}</p>
            <p className="text-sm">
              The {h.train.route} from {plan.airport}
              <Status t={h.train} />
            </p>
            {h.home && <p className="mt-1 text-xs text-ink-soft">Home about {h.home}</p>}
          </div>
        )
      )}
    </Card>
  )
}

const clamp = (v: string) => Math.max(0, Math.min(180, Number(v.replace(/\D/g, '')) || 0))

/** Your station and the minutes around it. No home address is asked for or kept. */
export function CommuteSettingsCard({ onError }: { onError: (e: unknown) => void }) {
  const [s, setS] = useState<CommuteSettings | null>(null)
  const [busy, setBusy] = useState(false)
  const [msg, setMsg] = useState<string | null>(null)
  const [problem, setProblem] = useState<string | null>(null)
  const load = useCallback(() => flightsApi.commute().then(setS).catch(onError), [onError])
  useEffect(() => {
    void load()
  }, [load])

  async function save(e: FormEvent) {
    e.preventDefault()
    if (!s) return
    setBusy(true)
    setMsg(null)
    setProblem(null)
    try {
      await flightsApi.saveCommute(s)
      await load()
      setMsg('Saved')
    } catch (err) {
      if (err instanceof Error) setProblem(err.message)
      else onError(err)
    } finally {
      setBusy(false)
    }
  }

  if (!s) return <Loading label="Loading commute settings" />
  const num = (key: 'minutesToStation' | 'minutesBeforeReport' | 'minutesAfterRelease', label: string) => (
    <Field label={label}>
      <input className={fieldCls} inputMode="numeric" value={s[key]} onChange={(e) => setS({ ...s, [key]: clamp(e.target.value) })} />
    </Field>
  )
  return (
    <form onSubmit={save} className="neu mt-6 rounded-3xl p-5">
      <h2 className="text-base font-bold">Commute by train</h2>
      <p className="mt-1 text-xs text-ink-soft">
        Pick your station and Flights shows when to leave and which train to catch, with a backup, for every trip from {s.airportName ? 'the airport' : 'your base'}. Only
        the station and these minutes are kept, never your address.
      </p>
      {s.stations.length === 0 ? (
        <p className="mt-3 text-sm text-ink-soft">Train times aren't loaded yet. They're fetched in the background; check back in a few minutes.</p>
      ) : (
        <div className="mt-3 grid gap-3">
          <Field label="Your station">
            <select className={fieldCls} value={s.stationId ?? ''} onChange={(e) => setS({ ...s, stationId: e.target.value || null })}>
              <option value="">None (use minutes before report)</option>
              {s.stations.map((x) => (
                <option key={x.id} value={x.id}>
                  {x.name}
                </option>
              ))}
            </select>
          </Field>
          <div className="grid grid-cols-3 items-end gap-2">
            {num('minutesToStation', 'Leave before train')}
            {num('minutesBeforeReport', 'At airport before report')}
            {num('minutesAfterRelease', 'Release to train home')}
          </div>
          <p className="text-xs text-ink-soft">
            Minutes. Your train gets to the airport that long before report, to walk from the train and through security; you leave home that long before it leaves; and the train home is the first one after release plus those minutes.
          </p>
          <label className="flex items-center gap-2 text-sm">
            <input type="checkbox" checked={s.showBackup} onChange={(e) => setS({ ...s, showBackup: e.target.checked })} />
            Show the train before yours as a backup
          </label>
        </div>
      )}
      {problem && <ErrorNotice message={problem} />}
      <Button type="submit" disabled={busy} className="mt-4 w-full">
        {busy ? 'Saving…' : 'Save'}
      </Button>
      {msg && <p className="mt-2 text-center text-xs font-semibold text-good">{msg}</p>}
      <p className="mt-3 text-[11px] text-ink-soft">
        Train times from {s.agency}'s public schedule
        {s.scheduleUntil ? `, good through ${shortDay(s.scheduleUntil)}` : ''}, with its live updates near the time. Live times can be off by a couple of minutes.
      </p>
    </form>
  )
}
