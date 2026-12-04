import { useState, type ChangeEvent, type FormEvent, type PointerEvent } from 'react'
import { petsApi, type GuideRowInfo, type GuideRowInput, type ImportPreview, type PetInfo, type PetPoint } from './api'
import { ask } from './confirm'
import { day, fieldCls, handlingText, labelCls, toGrams, usesPounds, weightText, type PetsProps } from './pets'
import { Button, Card, ErrorNotice, Loading, Page, PageHeader, smallBtn, smallBtnOn } from './ui'

// Smooth Pets' growth charts, feeding guide, handling window and history import (DECISIONS.md 363-366).

const DAY_MS = 86_400_000
const dayNumber = (iso: string) => {
  const [y, m, d] = iso.split('-').map(Number)
  return Date.UTC(y, m - 1, d) / DAY_MS
}
const local = (iso: string) => {
  const [y, m, d] = iso.split('-').map(Number)
  return new Date(y, m - 1, d)
}
/** "Oct 1, 2024". */
const fullDay = (iso: string) => local(iso).toLocaleDateString('en-US', { month: 'short', day: 'numeric', year: 'numeric' })
/** "Oct 2024". */
const monthYear = (iso: string) => local(iso).toLocaleDateString('en-US', { month: 'short', year: 'numeric' })

// ---- No handling after a feed (DECISIONS.md 364) ----

export function HandlingNote({ pet, today }: { pet: PetInfo; today: string }) {
  const text = handlingText(pet, today)
  if (!text) return null
  return (
    <p className="mt-6 rounded-2xl neu-inset px-4 py-3 text-sm" role="status">
      <span className="font-semibold">{text}</span>
      {pet.lastFed && <span className="text-ink-soft"> · fed {day(pet.lastFed)}</span>}
    </p>
  )
}

// ---- Growth charts (DECISIONS.md 366) ----

const W = 340
const H = 140
const pad = { l: 40, r: 10, t: 10, b: 22 }

function niceCeil(v: number) {
  if (v <= 0) return 1
  const pow = 10 ** Math.floor(Math.log10(v))
  return [1, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10].map((m) => m * pow).find((x) => x >= v - 1e-9) ?? 10 * pow
}

/** One measure over time: a single line, dates spaced as they fell, with a crosshair to read any point. */
function LineChart({ title, points, format, axis }: { title: string; points: PetPoint[]; format: (v: number) => string; axis: (v: number) => string }) {
  const [hover, setHover] = useState<number | null>(null)
  const first = dayNumber(points[0].on)
  const span = Math.max(1, dayNumber(points[points.length - 1].on) - first)
  const top = niceCeil(Math.max(...points.map((p) => p.value)))
  const x = (i: number) => pad.l + ((dayNumber(points[i].on) - first) / span) * (W - pad.l - pad.r)
  const y = (v: number) => pad.t + (1 - v / top) * (H - pad.t - pad.b)
  const line = points.map((p, i) => `${i ? 'L' : 'M'}${x(i).toFixed(1)},${y(p.value).toFixed(1)}`).join('')
  const h = hover === null ? null : points[hover]
  const latest = points[points.length - 1]

  function onMove(e: PointerEvent<SVGSVGElement>) {
    const box = e.currentTarget.getBoundingClientRect()
    const px = ((e.clientX - box.left) / box.width) * W
    let best = 0
    for (let i = 1; i < points.length; i++) if (Math.abs(x(i) - px) < Math.abs(x(best) - px)) best = i
    setHover(best)
  }

  return (
    <figure className="mt-4 first:mt-0">
      <figcaption className="flex items-baseline justify-between gap-3 text-xs">
        <span className="font-semibold">{title}</span>
        <span className="tabular-nums text-ink-soft" aria-live="polite">
          {h ? `${fullDay(h.on)}: ${format(h.value)}` : `${format(latest.value)} on ${fullDay(latest.on)}`}
        </span>
      </figcaption>
      <svg
        viewBox={`0 0 ${W} ${H}`}
        className="mt-2 w-full touch-none select-none"
        role="img"
        aria-label={`${title} went from ${format(points[0].value)} on ${fullDay(points[0].on)} to ${format(latest.value)} on ${fullDay(latest.on)}.`}
        onPointerMove={onMove}
        onPointerDown={onMove}
        onPointerLeave={() => setHover(null)}
      >
        {[0, 0.5, 1].map((f) => (
          <g key={f}>
            <line x1={pad.l} x2={W - pad.r} y1={y(top * f)} y2={y(top * f)} className="stroke-ink/10" strokeWidth={1} />
            <text x={pad.l - 6} y={y(top * f) + 3} textAnchor="end" className="fill-ink-soft text-[10px] tabular-nums">
              {axis(top * f)}
            </text>
          </g>
        ))}
        <path d={line} className="stroke-primary" strokeWidth={2} fill="none" strokeLinejoin="round" strokeLinecap="round" />
        {points.length <= 24 &&
          points.map((p, i) => <circle key={p.on + i} cx={x(i)} cy={y(p.value)} r={3} className="fill-primary stroke-surface" strokeWidth={1.5} />)}
        {[0, points.length - 1].map((i) => (
          <text key={i} x={x(i)} y={H - 6} textAnchor={i === 0 ? 'start' : 'end'} className="fill-ink-soft text-[10px]">
            {monthYear(points[i].on)}
          </text>
        ))}
        {h && hover !== null && (
          <g>
            <line x1={x(hover)} x2={x(hover)} y1={pad.t} y2={y(0)} className="stroke-ink-faint" strokeWidth={1} strokeDasharray="3 3" />
            <circle cx={x(hover)} cy={y(h.value)} r={4.5} className="fill-primary stroke-surface" strokeWidth={2} />
          </g>
        )}
      </svg>
    </figure>
  )
}

/** A bar with a rounded top, anchored to the baseline. */
function barPath(x: number, y: number, w: number, h: number) {
  const r = Math.min(4, w / 2, h)
  return `M${x},${y + h}V${y + r}Q${x},${y} ${x + r},${y}H${x + w - r}Q${x + w},${y} ${x + w},${y + r}V${y + h}Z`
}

/** Days between sheds: one bar for each shed after the first, the last 12. */
function ShedGapChart({ sheds }: { sheds: string[] }) {
  const [hover, setHover] = useState<number | null>(null)
  const gaps = sheds.slice(1).map((on, i) => ({ on, days: dayNumber(on) - dayNumber(sheds[i]) })).slice(-12)
  const top = niceCeil(Math.max(...gaps.map((g) => g.days)))
  const slot = (W - pad.l - pad.r) / gaps.length
  const barW = Math.min(28, slot - 2)
  const y = (v: number) => pad.t + (1 - v / top) * (H - pad.t - pad.b)
  const average = Math.round(gaps.reduce((n, g) => n + g.days, 0) / gaps.length)
  const h = hover === null ? null : gaps[hover]
  return (
    <figure className="mt-4 first:mt-0">
      <figcaption className="flex items-baseline justify-between gap-3 text-xs">
        <span className="font-semibold">Days between sheds</span>
        <span className="tabular-nums text-ink-soft" aria-live="polite">
          {h ? `Shed ${fullDay(h.on)}: ${h.days} days after the one before` : `About every ${average} days`}
        </span>
      </figcaption>
      <svg viewBox={`0 0 ${W} ${H}`} className="mt-2 w-full select-none" role="img" aria-label={`Sheds came about every ${average} days, from ${gaps.map((g) => g.days).join(', ')} days apart.`} onPointerLeave={() => setHover(null)}>
        {[0, 0.5, 1].map((f) => (
          <g key={f}>
            <line x1={pad.l} x2={W - pad.r} y1={y(top * f)} y2={y(top * f)} className="stroke-ink/10" strokeWidth={1} />
            <text x={pad.l - 6} y={y(top * f) + 3} textAnchor="end" className="fill-ink-soft text-[10px] tabular-nums">
              {Math.round(top * f)}
            </text>
          </g>
        ))}
        {gaps.map((g, i) => {
          const bx = pad.l + i * slot + (slot - barW) / 2
          return (
            <g key={g.on} onPointerEnter={() => setHover(i)} onPointerDown={() => setHover(i)}>
              <rect x={pad.l + i * slot} y={pad.t} width={slot} height={H - pad.t - pad.b} fill="transparent" />
              <path d={barPath(bx, y(g.days), barW, y(0) - y(g.days))} className={`fill-primary ${hover !== null && hover !== i ? 'opacity-40' : ''}`} />
            </g>
          )
        })}
        {[0, gaps.length - 1].map((i) => (
          <text key={i} x={i === 0 ? pad.l : W - pad.r} y={H - 6} textAnchor={i === 0 ? 'start' : 'end'} className="fill-ink-soft text-[10px]">
            {monthYear(gaps[i].on)}
          </text>
        ))}
      </svg>
    </figure>
  )
}

const POUND = 453.59237

/** Length and weight over time, and the days between sheds, once there are two points to draw. */
export function GrowthCard({ pet }: { pet: PetInfo }) {
  const pounds = usesPounds(pet.species)
  const weights = pounds ? pet.weights.map((p) => ({ on: p.on, value: Math.round((p.value / POUND) * 10) / 10 })) : pet.weights
  const showLength = pet.lengths.length >= 2
  const showWeight = weights.length >= 2
  const showGaps = pet.sheds.length >= 3
  if (!showLength && !showWeight && !showGaps) return null
  const grams = (v: number) => (v >= 1000 ? `${(v / 1000).toFixed(v % 1000 === 0 ? 0 : 1)} kg` : `${Math.round(v)} g`)
  return (
    <Card title="Growth">
      <div className="p-5 pt-3">
        {showLength && <LineChart title="Length" points={pet.lengths} format={(v) => `${v} in`} axis={(v) => `${Math.round(v)}″`} />}
        {showWeight && (
          <LineChart
            title="Weight"
            points={weights}
            format={(v) => (pounds ? `${v.toFixed(1)} lb` : weightText(v, pet.species))}
            axis={(v) => (pounds ? `${Math.round(v * 10) / 10} lb` : grams(v))}
          />
        )}
        {showGaps && <ShedGapChart sheds={pet.sheds} />}
      </div>
    </Card>
  )
}

// ---- Feeding guide (DECISIONS.md 365) ----

function rangeText(a: number | null, b: number | null, unit: string) {
  if (a == null && b == null) return null
  if (a != null && b != null) return a === b ? `${a} ${unit}` : `${a}–${b} ${unit}`
  return a != null ? `${a}+ ${unit}` : `up to ${b} ${unit}`
}

function ageRange(a: number | null, b: number | null) {
  const years = [a, b].every((v) => v == null || v % 12 === 0) && Math.max(a ?? 0, b ?? 0) >= 12
  return years ? rangeText(a == null ? null : a / 12, b == null ? null : b / 12, 'yr') : rangeText(a, b, 'mo')
}

const every = (from: number, to: number) => (from === to ? `every ${from} days` : `every ${from}–${to} days`)

export function GuideCard({ pet, run, busy }: { pet: PetInfo; run: PetsProps['run']; busy: boolean }) {
  const [editing, setEditing] = useState<GuideRowInfo | 'new' | null>(null)
  if ((pet.species !== 'snake' || pet.owner) && pet.guide.length === 0) return null
  const f = pet.feeding
  const mine = !pet.owner
  const pounds = usesPounds(pet.species)
  const weight = (g: number | null) => (g == null ? null : pounds ? Math.round((g / POUND) * 10) / 10 : g)

  async function importCsv(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0]
    e.target.value = ''
    if (!file) return
    if (pet.guide.length && !(await ask(`Replace the ${pet.guide.length} ${pet.guide.length === 1 ? 'row' : 'rows'} in ${pet.name}’s guide with this file?`, { yes: 'Replace' }))) return
    await run(() => petsApi.importGuide(pet.id, file))
  }

  async function remove(r: GuideRowInfo) {
    if (await ask(`Delete the ${r.prey} row?`, { yes: 'Delete', danger: true })) await run(() => petsApi.deleteGuideRow(r.id))
  }

  return (
    <Card title="Feeding guide">
      <div className="p-5 pt-3 text-sm">
        {f ? (
          <>
            <p>
              <span className="font-semibold">{f.prey}</span>
              {f.preyWeight ? ` (${f.preyWeight})` : ''} · {every(f.everyFrom, f.everyTo)}
            </p>
            <p className="mt-0.5 text-xs text-ink-soft">
              {f.byHand ? 'Picked by hand' : `The row ${pet.name}’s age and size fit`}
              {pet.lastPrey ? ` · last fed ${pet.lastPrey}` : ''}
            </p>
            {f.moveUp && <p className="mt-3 rounded-xl bg-gold/20 px-3 py-2 font-semibold">Time to move up to {f.moveUp}?</p>}
          </>
        ) : (
          <p className="text-ink-soft">
            {pet.guide.length
              ? `No row fits what’s known about ${pet.name} yet. Set a birthday, log a weight or a shed length, or pick a row.`
              : `Add rows by age, length or weight, each with a prey size and how often. The row that fits ${pet.name} sets the feeding window.`}
          </p>
        )}
        {pet.guide.length > 0 && (
          <ul className="mt-4 divide-y divide-ink/[0.07] rounded-2xl neu-inset">
            {pet.guide.map((r) => {
              const using = f?.rowId === r.id
              const fits = [ageRange(r.ageFrom, r.ageTo), rangeText(r.lengthFrom, r.lengthTo, 'in'), rangeText(weight(r.weightFrom), weight(r.weightTo), pounds ? 'lb' : 'g')]
                .filter(Boolean)
                .join(' · ')
              return (
                <li key={r.id} className="flex items-center gap-2 px-4 py-2.5">
                  <button type="button" onClick={() => mine && setEditing(r)} className="min-w-0 flex-1 text-left">
                    <span className="block font-semibold">
                      {r.prey}
                      {r.preyWeight ? <span className="font-normal text-ink-soft"> ({r.preyWeight})</span> : null}
                    </span>
                    <span className="block text-xs text-ink-soft">{[fits || 'Any size', every(r.everyFrom, r.everyTo)].join(' · ')}</span>
                  </button>
                  {mine ? (
                    <>
                      <button
                        type="button"
                        disabled={busy || (using && !!f?.byHand)}
                        onClick={() => void run(() => petsApi.pickGuideRow(pet.id, r.id))}
                        className={using ? smallBtnOn : smallBtn}
                        aria-label={using ? `Using ${r.prey}` : `Use ${r.prey}`}
                      >
                        {using ? 'Using' : 'Use'}
                      </button>
                      <button type="button" disabled={busy} onClick={() => void remove(r)} className={`${smallBtn} text-danger`} aria-label={`Delete the ${r.prey} row`}>
                        ✕
                      </button>
                    </>
                  ) : (
                    using && <span className="text-xs font-semibold text-ink-soft">Now</span>
                  )}
                </li>
              )
            })}
          </ul>
        )}
        {mine && f?.byHand && (
          <button type="button" disabled={busy} onClick={() => void run(() => petsApi.pickGuideRow(pet.id, null))} className={`${smallBtn} mt-3`}>
            Pick by age and size instead
          </button>
        )}
        {editing ? (
          <GuideForm
            key={editing === 'new' ? 'new' : editing.id}
            initial={editing === 'new' ? null : editing}
            pounds={pounds}
            busy={busy}
            onCancel={() => setEditing(null)}
            onSave={async (input) => {
              const ok = await run(() => (editing === 'new' ? petsApi.addGuideRow(pet.id, input) : petsApi.updateGuideRow(editing.id, input)))
              if (ok) setEditing(null)
            }}
          />
        ) : (
          mine && (
            <div className="mt-4 flex flex-wrap gap-2">
              <button type="button" onClick={() => setEditing('new')} className={smallBtn}>
                Add a row
              </button>
              <label className={`${smallBtn} cursor-pointer`}>
                Import a guide CSV
                <input type="file" accept=".csv,text/csv" className="sr-only" disabled={busy} onChange={(e) => void importCsv(e)} />
              </label>
            </div>
          )
        )}
      </div>
    </Card>
  )
}

const text = (v: number | null) => (v == null ? '' : String(v))
const num = (s: string) => (s.trim() === '' ? null : Number(s))

function Pair({ label, a, b, onA, onB }: { label: string; a: string; b: string; onA: (v: string) => void; onB: (v: string) => void }) {
  return (
    <div className="mt-3">
      <span className={labelCls}>{label}</span>
      <div className="flex items-center gap-2">
        <input value={a} onChange={(e) => onA(e.target.value)} inputMode="decimal" placeholder="From" aria-label={`${label} from`} className={fieldCls} />
        <span className="mt-1 text-ink-soft">–</span>
        <input value={b} onChange={(e) => onB(e.target.value)} inputMode="decimal" placeholder="To" aria-label={`${label} to`} className={fieldCls} />
      </div>
    </div>
  )
}

function GuideForm({
  initial,
  pounds,
  busy,
  onSave,
  onCancel,
}: {
  initial: GuideRowInfo | null
  pounds: boolean
  busy: boolean
  onSave: (r: GuideRowInput) => Promise<void>
  onCancel: () => void
}) {
  const shown = (g: number | null) => (g == null ? '' : pounds ? String(Math.round((g / POUND) * 10) / 10) : String(g))
  const [ageFrom, setAgeFrom] = useState(text(initial?.ageFrom ?? null))
  const [ageTo, setAgeTo] = useState(text(initial?.ageTo ?? null))
  const [lengthFrom, setLengthFrom] = useState(text(initial?.lengthFrom ?? null))
  const [lengthTo, setLengthTo] = useState(text(initial?.lengthTo ?? null))
  const [weightFrom, setWeightFrom] = useState(shown(initial?.weightFrom ?? null))
  const [weightTo, setWeightTo] = useState(shown(initial?.weightTo ?? null))
  const [prey, setPrey] = useState(initial?.prey ?? '')
  const [preyWeight, setPreyWeight] = useState(initial?.preyWeight ?? '')
  const [everyFrom, setEveryFrom] = useState(text(initial?.everyFrom ?? null))
  const [everyTo, setEveryTo] = useState(text(initial?.everyTo ?? null))
  const grams = (s: string) => {
    const n = num(s)
    return n == null ? null : Math.round(toGrams(n, pounds ? 'cat' : 'snake') * 10) / 10
  }

  function save(e: FormEvent) {
    e.preventDefault()
    const from = num(everyFrom)
    void onSave({
      ageFrom: num(ageFrom),
      ageTo: num(ageTo),
      lengthFrom: num(lengthFrom),
      lengthTo: num(lengthTo),
      weightFrom: grams(weightFrom),
      weightTo: grams(weightTo),
      prey: prey.trim(),
      preyWeight: preyWeight.trim() || null,
      everyFrom: from ?? 0,
      everyTo: num(everyTo) ?? from ?? 0,
    })
  }

  return (
    <form onSubmit={save} className="mt-4 rounded-2xl neu-inset p-4">
      <p className="text-xs text-ink-soft">Leave any range open. The row whose ranges fit sets the prey and the feeding window.</p>
      <div className="mt-1 flex gap-3">
        <label className="min-w-0 flex-1">
          <span className={labelCls}>Prey size</span>
          <input value={prey} onChange={(e) => setPrey(e.target.value)} maxLength={60} required placeholder="Small rat" className={fieldCls} />
        </label>
        <label className="w-28 shrink-0">
          <span className={labelCls}>Prey weight</span>
          <input value={preyWeight} onChange={(e) => setPreyWeight(e.target.value)} maxLength={30} placeholder="25–35 g" className={fieldCls} />
        </label>
      </div>
      <Pair label="Feed every (days)" a={everyFrom} b={everyTo} onA={setEveryFrom} onB={setEveryTo} />
      <Pair label="Age (months)" a={ageFrom} b={ageTo} onA={setAgeFrom} onB={setAgeTo} />
      <Pair label="Length (inches)" a={lengthFrom} b={lengthTo} onA={setLengthFrom} onB={setLengthTo} />
      <Pair label={`Weight (${pounds ? 'lb' : 'g'})`} a={weightFrom} b={weightTo} onA={setWeightFrom} onB={setWeightTo} />
      <div className="mt-4 flex gap-2">
        <Button type="submit" disabled={busy || !prey.trim() || !everyFrom.trim()}>
          {initial ? 'Save row' : 'Add row'}
        </Button>
        <button type="button" onClick={onCancel} className={smallBtn}>
          Cancel
        </button>
      </div>
    </form>
  )
}

// ---- History import (DECISIONS.md 363) ----

type ImportRow = ImportPreview['rows'][number]

const statusWord = { new: null, duplicate: 'Already logged', problem: 'Not saved' } as const

function ImportLine({ r, pet }: { r: ImportRow; pet: PetInfo }) {
  const what =
    r.kind === 'feed'
      ? [r.outcome === 'refused' ? 'Refused' : 'Fed', r.prey].filter(Boolean).join(' · ')
      : r.kind === 'shed'
        ? ['Shed', r.lengthInches != null ? `${r.lengthInches} in` : null].filter(Boolean).join(' · ')
        : r.kind === 'weight'
          ? `Weight · ${r.weightGrams != null ? weightText(r.weightGrams, pet.species) : '?'}`
          : (r.notes ?? 'Row')
  const word = statusWord[r.status]
  return (
    <li className="flex gap-3 px-5 py-2.5 text-sm">
      <span className="w-24 shrink-0 tabular-nums">{r.on ? fullDay(r.on) : '—'}</span>
      <span className="min-w-0 flex-1">
        <span className="block">{what}</span>
        {r.note && <span className={`block text-xs ${r.status === 'problem' ? 'text-danger' : 'text-gold-ink'}`}>{r.note}</span>}
        <span className="block text-xs text-ink-soft">
          {r.table}, row {r.line}
        </span>
      </span>
      {word && <span className={`shrink-0 text-xs font-semibold ${r.status === 'problem' ? 'text-danger' : 'text-ink-soft'}`}>{word}</span>}
    </li>
  )
}

const kindWord: Record<string, string> = { feed: 'Feeds', shed: 'Sheds', weight: 'Weights', mixed: 'Records' }

/** #/pets/import/&lt;pet&gt;: CSV files (or a zip of them) read into a preview, saved once you confirm. */
export function ImportScreen({ id, data, error, busy, run, load }: PetsProps & { id: string }) {
  const pet = data?.pets.find((p) => p.id === id)
  const [files, setFiles] = useState<File[]>([])
  const [preview, setPreview] = useState<ImportPreview | null>(null)
  const [problem, setProblem] = useState<string | null>(null)
  const [reading, setReading] = useState(false)
  const [showAll, setShowAll] = useState(false)
  const back = { href: `#/pets/pet/${id}`, label: pet?.name ?? 'Pet' }

  async function choose(e: ChangeEvent<HTMLInputElement>) {
    const list = [...(e.target.files ?? [])]
    e.target.value = ''
    if (list.length === 0) return
    setFiles(list)
    setPreview(null)
    setProblem(null)
    setShowAll(false)
    setReading(true)
    try {
      setPreview(await petsApi.importHistory(id, list, false))
    } catch (err) {
      setProblem(err instanceof Error ? err.message : 'Couldn’t read those files.')
    } finally {
      setReading(false)
    }
  }

  async function save() {
    await run(async () => {
      const saved = await petsApi.importHistory(id, files, true)
      setPreview(saved)
      if (!saved.overview) throw new Error('Nothing was saved.')
      return saved.overview
    })
  }

  if (!data)
    return (
      <Page>
        <PageHeader title="Import history" back={back} />
        {error ? <div className="mt-6">{<ErrorNotice message={error} onRetry={load} />}</div> : <Loading shape="list" />}
      </Page>
    )
  if (!pet)
    return (
      <Page>
        <PageHeader title="Import history" back={{ href: '#/pets/list', label: 'Your pets' }} />
        <p className="mt-6 rounded-2xl neu-inset px-4 py-3 text-sm text-ink-soft">That pet isn’t on your list anymore.</p>
      </Page>
    )

  const rows = [...(preview?.rows ?? [])].sort((a, b) => (a.on ?? '9999').localeCompare(b.on ?? '9999') || a.table.localeCompare(b.table) || a.line - b.line)
  const flagged = rows.filter((r) => r.status === 'problem' || r.note)
  return (
    <Page>
      <PageHeader title="Import history" sub={pet.name} back={back} />
      {error && (
        <div className="mt-6">
          <ErrorNotice message={error} />
        </div>
      )}
      {preview?.saved ? (
        <Card>
          <div className="p-5 text-sm">
            <p className="font-semibold">
              Saved {preview.new} {preview.new === 1 ? 'record' : 'records'} to {pet.name}’s log.
            </p>
            {preview.newRoutine && <p className="mt-1 text-ink-soft">{preview.newRoutine}</p>}
            <a href={back.href} className="mt-4 block">
              <Button>Back to {pet.name}</Button>
            </a>
          </div>
        </Card>
      ) : (
        <Card>
          <div className="p-5 text-sm">
            <p>
              Choose the CSV files for {pet.name}’s history, or a zip of them. From Numbers, File › Export To › CSV makes one file per table: name feeding tables by
              prey size (“Pinky”, “Small rat”) and add tables for sheds or weights.
            </p>
            <p className="mt-2 text-ink-soft">
              Dates without a year are worked out from {pet.name}’s birthday, smallest prey first. A CSV with Date and Type columns (fed, refused, shed, weight) and
              optional Prey, Length, Weight and Notes works too.
            </p>
            <label className={`${smallBtnOn} mt-4 cursor-pointer px-4 py-2.5 text-sm`}>
              {files.length ? 'Choose other files' : 'Choose files'}
              <input type="file" multiple accept=".csv,.zip,text/csv,application/zip" className="sr-only" onChange={(e) => void choose(e)} />
            </label>
            {files.length > 0 && <p className="mt-2 text-xs text-ink-soft">{files.map((f) => f.name).join(', ')}</p>}
          </div>
        </Card>
      )}
      {reading && <Loading shape="list" />}
      {problem && (
        <div className="mt-6">
          <ErrorNotice message={problem} />
        </div>
      )}
      {preview && !preview.saved && (
        <>
          <Card title="What’s in the files">
            <ul className="divide-y divide-ink/[0.07]">
              {preview.tables.map((t) => (
                <li key={t.name} className="px-5 py-2.5 text-sm">
                  <span className="font-semibold">{t.name}</span>
                  <span className="text-ink-soft">
                    {' · '}
                    {[`${kindWord[t.kind] ?? 'Records'}: ${t.rows}`, t.kind === 'feed' && t.prey && t.prey !== t.name ? t.prey : null, t.everyDays ? `every ${t.everyDays} days` : null]
                      .filter(Boolean)
                      .join(' · ')}
                  </span>
                </li>
              ))}
            </ul>
          </Card>
          <Card>
            <div className="p-5 text-sm">
              <p className="font-semibold">
                {preview.new} new · {preview.duplicates} already logged · {preview.problems} not saved
              </p>
              {preview.birthday && !pet.birthday && <p className="mt-1 text-ink-soft">Birthday from the files: {fullDay(preview.birthday)}. It’s set on {pet.name} too.</p>}
              {preview.newRoutine && <p className="mt-1 text-ink-soft">{preview.newRoutine}</p>}
              <Button disabled={busy || preview.new === 0} onClick={() => void save()} className="mt-4">
                {preview.new === 0 ? 'Nothing new to save' : `Save ${preview.new} ${preview.new === 1 ? 'record' : 'records'}`}
              </Button>
            </div>
          </Card>
          {flagged.length > 0 && (
            <Card title="Check these">
              <ul className="divide-y divide-ink/[0.07]">
                {flagged.map((r) => (
                  <ImportLine key={`${r.table}:${r.line}`} r={r} pet={pet} />
                ))}
              </ul>
            </Card>
          )}
          <Card title="Every row">
            {showAll ? (
              <ul className="divide-y divide-ink/[0.07]">
                {rows.map((r) => (
                  <ImportLine key={`${r.table}:${r.line}`} r={r} pet={pet} />
                ))}
              </ul>
            ) : (
              <div className="p-5 pt-3">
                <button type="button" onClick={() => setShowAll(true)} className={smallBtn}>
                  Show all {rows.length} rows
                </button>
              </div>
            )}
          </Card>
        </>
      )}
    </Page>
  )
}
