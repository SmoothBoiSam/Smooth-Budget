import { useCallback, useEffect, useState, type ChangeEvent } from 'react'
import { ApiError, paydayApi, type ScheduleMonth } from './api'
import { byYear } from './groups'
import { useRemembered } from './offline'
import { Caret, ErrorNotice, Loading, Page, PageHeader, Sections } from './ui'
import { formatCents, formatDay } from './format'

const hm = (minutes: number) => `${Math.floor(minutes / 60)}:${String(minutes % 60).padStart(2, '0')}`
const monthLabel = (y: number, m: number) => new Date(y, m - 1, 1).toLocaleDateString('en-US', { month: 'long', year: 'numeric' })

type Act = (action: () => Promise<unknown>, message: string) => Promise<void>

/**
 * Flights → Schedule (DECISIONS.md 427; it was on Income until then): import a month's SkedPlus+ export, check its trips
 * before confirming, and every month imported, by year, each with its choices (reserve, overtime, dropped trips, paid
 * entries), an updated upload and Remove. Pay forecasts read these as before.
 */
export default function ScheduleScreen({ onSignedOut }: { onSignedOut: () => void }) {
  const [months, setMonths] = useState<ScheduleMonth[] | null>(null)
  const [preview, setPreview] = useState<{ file: File; month: ScheduleMonth; replaces: boolean; fills: boolean } | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const fail = useCallback(
    (e: unknown) => {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(e instanceof Error ? e.message : 'Something went wrong.')
    },
    [onSignedOut],
  )
  const load = useCallback(() => paydayApi.schedule().then(setMonths).catch(fail), [fail])
  useEffect(() => {
    void load()
  }, [load])

  async function act(action: () => Promise<unknown>, message: string) {
    setBusy(true)
    setError(null)
    try {
      await action()
      setNotice(message)
      await load()
    } catch (e) {
      fail(e)
    } finally {
      setBusy(false)
    }
  }

  async function pickSchedule(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0]
    e.target.value = ''
    if (!file) return
    setError(null)
    try {
      const r = await paydayApi.previewSchedule(file)
      setPreview({ file, month: r.month, replaces: r.replaces, fills: r.fills === true })
      setTimeout(() => document.getElementById('schedule-preview')?.scrollIntoView({ behavior: 'smooth', block: 'start' }), 50)
    } catch (err) {
      fail(err)
    }
  }

  // Only the newest month's schedule starts open; the rest are a tap away, by year (DECISIONS.md 380).
  const newest = (months ?? []).reduce<ScheduleMonth | null>((a, b) => (!a || b.year * 12 + b.month > a.year * 12 + a.month ? b : a), null)
  return (
    <Page>
      <PageHeader title="Schedule" back={{ href: '#/flights', label: 'Flights' }} />
      {notice && (
        <p role="status" className="mt-4 rounded-2xl neu-inset px-4 py-3 text-sm text-good">
          {notice}
        </p>
      )}
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}

      <section className="mt-6">
        <h2 className="px-1 text-sm font-semibold text-ink-soft">Import a schedule</h2>
        <p className="px-1 text-xs text-ink-faint">
          SkedPlus+ text export (.txt) or CSV. Re-importing a month replaces it. The CSV for a month you imported as text adds each flight&apos;s aircraft type to it.
        </p>
        <label className="mt-2 block cursor-pointer rounded-2xl neu py-3 text-center text-sm font-medium focus-within:ring-2 focus-within:ring-accent">
          Import a schedule
          <input type="file" accept=".txt,.csv,text/plain,text/csv" onChange={(e) => void pickSchedule(e)} className="sr-only" />
        </label>
        {preview && (
          <div id="schedule-preview" className="mt-3 scroll-mt-4 neu rounded-3xl p-5 ring-2 ring-accent">
            <p className="text-sm font-semibold">
              {monthLabel(preview.month.year, preview.month.month)}: {preview.month.trips.length} trips, {hm(preview.month.creditMinutes)} credit
              {preview.replaces ? ' (replaces the month you imported before)' : ''}
            </p>
            <p className="text-xs text-ink-soft">
              {preview.fills
                ? 'This adds each flight\'s aircraft type from the CSV to the text schedule you imported. Its times, credit and crew stay as they are.'
                : 'Check the trips, then confirm.'}
            </p>
            <MonthBody m={preview.month} />
            <div className="mt-3 flex gap-3">
              <button type="button" onClick={() => setPreview(null)} className="flex-1 rounded-2xl neu py-3 text-sm font-semibold text-danger">
                Cancel
              </button>
              <button
                type="button"
                disabled={busy}
                onClick={() =>
                  void act(async () => {
                    await paydayApi.importSchedule(preview.file)
                    setPreview(null)
                  }, preview.fills
                    ? `Added the aircraft types to ${monthLabel(preview.month.year, preview.month.month)}.`
                    : `Imported ${monthLabel(preview.month.year, preview.month.month)}. Your trips and pay forecast are updated.`)
                }
                className="flex-1 rounded-2xl bg-primary shadow-neu-sm py-3 text-sm font-semibold text-primary-ink disabled:opacity-50"
              >
                {preview.fills ? 'Add the aircraft types' : 'Confirm import'}
              </button>
            </div>
          </div>
        )}
      </section>

      <section className="mt-6">
        <h2 className="px-1 text-sm font-semibold text-ink-soft">Past schedules</h2>
        {!months && !error && <Loading shape="list" />}
        {months?.length === 0 && <p className="mt-2 px-1 text-sm text-ink-soft">No schedules imported yet.</p>}
        {months && months.length > 0 && (
          <Sections sections={byYear(months, (m) => m.year)} note={(list) => `${list.length} ${list.length === 1 ? 'month' : 'months'}`}>
            {(list) => (
              <ul className="space-y-3">
                {[...list]
                  .sort((a, b) => b.year * 12 + b.month - (a.year * 12 + a.month))
                  .map((m) => (
                    <li key={`${m.year}-${m.month}`}>
                      <MonthCard m={m} busy={busy} act={act} onUpdate={(e) => void pickSchedule(e)} newest={m === newest} />
                    </li>
                  ))}
              </ul>
            )}
          </Sections>
        )}
      </section>
    </Page>
  )
}

function MonthBody({ m, onOvertime, onPaid, onDropped }: { m: ScheduleMonth; onOvertime?: (key: string) => void; onPaid?: (key: string) => void; onDropped?: (key: string) => void }) {
  return (
    <>
      {m.shortfallMinutes > 0 && (
        <p className="mt-2 text-xs text-ink-soft">
          {hm(m.shortfallMinutes)} below the line guarantee: no top-up is assumed, so the checks are lighter (information only).
        </p>
      )}
      {m.overrideMinutes > 0 && <p className="mt-2 text-xs text-good">{hm(m.overrideMinutes)} above 87 hours: the override is forecast (an estimate).</p>}
      <ul className="mt-2 space-y-2">
        {m.trips.map((t) => (
          <li key={t.key} className={`rounded-lg neu-inset px-3 py-2 ${t.dropped ? 'opacity-60' : ''}`}>
            <div className={`flex items-baseline justify-between gap-2 text-sm ${t.dropped ? 'line-through' : ''}`}>
              <span className="font-medium">
                {t.code} · {formatDay(t.start)}–{formatDay(t.end)}
              </span>
              <span className="font-semibold tabular-nums">{formatCents(t.payCents)}</span>
            </div>
            <p className="text-xs text-ink-soft">
              {hm(t.creditMinutes)} credit · {hm(t.tafbMinutes)} away · {t.revenueLegs} boarded legs · credit {formatCents(t.creditPayCents)}, boarding {formatCents(t.boardingCents)}, per diem{' '}
              {formatCents(t.perDiemCents)}
            </p>
            <p className="text-xs text-ink-faint">{t.days.map((d) => `${formatDay(d.date)} ${d.route} (${hm(d.creditMinutes)})`).join(' · ')}</p>
            {onOvertime && (
              <label className="mt-1 flex items-center gap-2 text-xs">
                <input type="checkbox" checked={t.overtime} onChange={() => onOvertime(t.key)} className="accent-accent" />
                Flown as overtime (1.5×)
              </label>
            )}
            {onDropped && (
              <label className="mt-1 flex items-center gap-2 text-xs">
                <input type="checkbox" checked={t.dropped} onChange={() => onDropped(t.key)} className="accent-accent" />
                I dropped this trip (left out of pay)
              </label>
            )}
          </li>
        ))}
        {m.entries.map((e) => (
          <li key={e.key} className="rounded-2xl neu-inset px-4 py-3 text-sm">
            <span className="font-medium">{e.code}</span> · {formatDay(e.start.slice(0, 10))}–{formatDay(e.end.slice(0, 10))} · {hm(e.creditMinutes)} credit
            {onPaid ? (
              <label className="mt-1 flex items-center gap-2 text-xs">
                <input type="checkbox" checked={e.paid} onChange={() => onPaid(e.key)} className="accent-accent" />
                This is paid (treated as unpaid unless you switch it on)
              </label>
            ) : (
              <span className="block text-xs text-ink-soft">Treated as unpaid.</span>
            )}
          </li>
        ))}
      </ul>
      {m.warnings.length > 0 && (
        <ul className="mt-2 space-y-1">
          {m.warnings.map((w) => (
            <li key={w} className="text-xs text-gold-ink">
              {w}
            </li>
          ))}
        </ul>
      )}
      <details className="mt-2 text-xs text-ink-soft">
        <summary className="cursor-pointer">Credit checks ({m.checks.length})</summary>
        <ul className="mt-1 space-y-0.5">
          {m.checks.map((c) => (
            <li key={c}>{c}</li>
          ))}
        </ul>
      </details>
    </>
  )
}

function MonthCard({ m, busy, act, onUpdate, newest }: { m: ScheduleMonth; busy: boolean; act: Act; onUpdate: (e: ChangeEvent<HTMLInputElement>) => void; newest: boolean }) {
  const overtime = m.trips.filter((t) => t.overtime).map((t) => t.key)
  const paid = m.entries.filter((e) => e.paid).map((e) => e.key)
  const dropped = m.trips.filter((t) => t.dropped).map((t) => t.key)
  const [open, setOpen] = useRemembered(`schedule.${m.year}-${m.month}`, newest)
  const save = (reserve: boolean, ot: string[], pe: string[], dr: string[] = dropped) =>
    void act(() => paydayApi.setChoices(m.year, m.month, reserve, ot, pe, dr), 'Saved. The forecast is updated.')
  const flip = (list: string[], key: string) => (list.includes(key) ? list.filter((k) => k !== key) : [...list, key])
  return (
    <div className="rounded-2xl neu p-4">
      <h3>
        <button type="button" onClick={() => setOpen(!open)} aria-expanded={open} className="flex w-full items-baseline justify-between gap-2 text-left">
          <span className="flex items-center gap-1 font-semibold">
            <Caret open={open} />
            {monthLabel(m.year, m.month)}
          </span>
          <span className="text-xs font-normal text-ink-soft">
            {hm(m.creditMinutes)} credit · {m.trips.length - dropped.length} trips · {m.source === 'text' ? 'text export' : 'CSV (estimated)'}
          </span>
        </button>
      </h3>
      {open && (
        <>
      <label className="mt-2 flex items-center gap-2 text-sm">
        <input type="checkbox" checked={m.reserve} disabled={busy} onChange={() => save(!m.reserve, overtime, paid)} className="accent-accent" />
        Reserve this month (the 76-hour guarantee, split across the two checks)
      </label>
      <MonthBody
        m={m}
        onOvertime={(k) => save(m.reserve, flip(overtime, k), paid)}
        onPaid={(k) => save(m.reserve, overtime, flip(paid, k))}
        onDropped={(k) => save(m.reserve, overtime, paid, flip(dropped, k))}
      />
      <p className="mt-3 text-xs text-ink-soft">Picked up or traded a trip? Upload the updated export for this month: it replaces the month and keeps your choices for trips that are still there.</p>
      <div className="mt-2 flex items-center justify-between gap-3">
        <label className="cursor-pointer rounded-lg neu-sm px-3 py-1.5 text-xs font-semibold text-ink-soft">
          Upload an updated schedule
          <input type="file" accept=".txt,.csv,text/plain,text/csv" onChange={onUpdate} className="sr-only" />
        </label>
        <button type="button" disabled={busy} onClick={() => void act(() => paydayApi.removeMonth(m.year, m.month), `Removed ${monthLabel(m.year, m.month)}.`)} className="text-xs font-medium text-danger">
          Remove this month
        </button>
      </div>
        </>
      )}
    </div>
  )
}
