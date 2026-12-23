import { useState, type FormEvent, type ReactNode } from 'react'
import { createPortal } from 'react-dom'
import { type OvernightInfo, type OvernightInput } from './api'
import { hotelInput } from './hotelInput'
import { fieldCls } from './pets'
import { Chips, Field } from './PetsParts'
import { Button, Row, Rows, Section, sheetCls } from './ui'

// A hotel's details (DECISIONS.md 462): your rating, then a row for each thing it has or doesn't. Every one is optional;
// a row says "Not set" until you tap it and pick.

/** Tap a star to rate; tap the same one again to clear it. */
export function StarPicker({ value, onPick, label = 'Your rating', size = 'text-xl' }: { value: number | null; onPick: (n: number | null) => void; label?: string; size?: string }) {
  return (
    <span role="radiogroup" aria-label={label} className="inline-flex gap-1">
      {[1, 2, 3, 4, 5].map((n) => (
        <button
          key={n}
          type="button"
          role="radio"
          aria-checked={value === n}
          aria-label={`${n} ${n === 1 ? 'star' : 'stars'}`}
          onClick={() => onPick(value === n ? null : n)}
          className={`${size} leading-none ${value != null && n <= value ? 'text-gold' : 'text-ink/20'}`}
        >
          ★
        </button>
      ))}
    </span>
  )
}

type Detail = 'breakfast' | 'shuttle' | 'microwave' | 'fridge' | 'gym' | 'pool' | 'notes'

const BREAKFAST = [
  { value: 'free', label: 'Free' },
  { value: 'paid', label: 'Paid' },
  { value: 'none', label: 'No Breakfast' },
]
const MICROWAVE = [
  { value: 'room', label: 'In the Room' },
  { value: 'hotel', label: 'In the Hotel' },
  { value: 'none', label: 'No Microwave' },
]
const FRIDGE = [
  { value: 'room', label: 'In the Room' },
  { value: 'none', label: 'Not in the Room' },
]
const GYM = [
  { value: 'yes', label: 'Has a Gym' },
  { value: 'none', label: 'No Gym' },
]
const POOL = [
  { value: 'yes', label: 'Has a Pool' },
  { value: 'none', label: 'No Pool' },
]
const TITLES: Record<Detail, string> = {
  breakfast: 'Breakfast',
  shuttle: 'Shuttle',
  microwave: 'Microwave',
  fridge: 'Refrigerator',
  gym: 'Gym',
  pool: 'Pool',
  notes: 'Notes',
}

const stars = (n: number | null) => (n ? '★'.repeat(n) : null)
const join = (...parts: (string | null | undefined)[]) => parts.filter(Boolean).join(' · ') || null

/** What a row says: the choice and its detail, or null when it isn't set. */
function summary(o: OvernightInfo, d: Detail): string | null {
  switch (d) {
    case 'breakfast':
      return o.breakfast === 'none' ? 'No breakfast' : o.breakfast ? join(o.breakfast === 'free' ? 'Free' : 'Paid', stars(o.breakfastRating)) : null
    case 'shuttle':
      return join(o.shuttleName, o.shuttlePhone)
    case 'microwave':
      return o.microwave === 'room' ? 'In the room' : o.microwave === 'hotel' ? (o.microwaveWhere ?? 'In the hotel') : o.microwave === 'none' ? 'No microwave' : null
    case 'fridge':
      return o.fridge === 'room' ? 'In the room' : o.fridge === 'none' ? 'Not in the room' : null
    case 'gym':
      return o.gym === 'yes' ? (o.gymEquipment ?? 'Has a gym') : o.gym === 'none' ? 'No gym' : null
    case 'pool':
      return o.pool === 'yes' ? 'Has a pool' : o.pool === 'none' ? 'No pool' : null
    case 'notes':
      return o.notes
  }
}

/** The rating and the rows. save sends the whole hotel with the change. */
export function HotelDetails({ o, busy, save }: { o: OvernightInfo; busy: boolean; save: (change: Partial<OvernightInput>) => Promise<boolean> }) {
  const [open, setOpen] = useState<Detail | null>(null)
  const row = (d: Detail) => {
    const text = summary(o, d)
    return (
      <Row
        key={d}
        label={<span className="font-semibold">{TITLES[d]}</span>}
        hint={text ? <span className="whitespace-pre-line">{text}</span> : <span className="text-ink-faint">Not set</span>}
        onClick={() => setOpen(d)}
      />
    )
  }
  return (
    <>
      <Section title="Your Rating">
        <div className="px-1">
          <StarPicker value={o.rating} onPick={(n) => void save({ rating: n })} size="text-3xl" />
        </div>
      </Section>
      <Section title="Hotel">
        <Rows>{(['breakfast', 'shuttle', 'microwave', 'fridge', 'gym', 'pool', 'notes'] as Detail[]).map(row)}</Rows>
      </Section>
      {open && <DetailSheet o={o} detail={open} busy={busy} save={save} onClose={() => setOpen(null)} />}
    </>
  )
}

/** One detail's choices, saved together. Clear sets it back to not set. */
function DetailSheet({
  o,
  detail,
  busy,
  save,
  onClose,
}: {
  o: OvernightInfo
  detail: Detail
  busy: boolean
  save: (change: Partial<OvernightInput>) => Promise<boolean>
  onClose: () => void
}) {
  const [v, setV] = useState(hotelInput(o))
  const set = (change: Partial<OvernightInput>) => setV({ ...v, ...change })
  const text = (value: string | null | undefined) => value?.trim() || null

  // The fields this sheet owns, as typed; Clear sends them all empty.
  const owned: Record<Detail, Partial<OvernightInput>> = {
    breakfast: { breakfast: v.breakfast, breakfastRating: v.breakfast === 'none' ? null : v.breakfastRating },
    shuttle: { shuttleName: text(v.shuttleName), shuttlePhone: text(v.shuttlePhone) },
    microwave: { microwave: v.microwave, microwaveWhere: v.microwave === 'hotel' ? text(v.microwaveWhere) : null },
    fridge: { fridge: v.fridge },
    gym: { gym: v.gym, gymEquipment: v.gym === 'yes' ? text(v.gymEquipment) : null },
    pool: { pool: v.pool },
    notes: { notes: text(v.notes) },
  }
  const cleared = Object.fromEntries(Object.keys(owned[detail]).map((k) => [k, null])) as Partial<OvernightInput>
  const isSet = summary(o, detail) != null

  async function submit(change: Partial<OvernightInput>, e?: FormEvent) {
    e?.preventDefault()
    if (await save(change)) onClose()
  }

  let body: ReactNode
  switch (detail) {
    case 'breakfast':
      body = (
        <>
          <Chips<string> options={BREAKFAST} value={v.breakfast ?? ''} onChange={(x) => set({ breakfast: x })} label="Breakfast" />
          {(v.breakfast === 'free' || v.breakfast === 'paid') && (
            <div className="mt-4">
              <span className="block text-xs font-semibold text-ink-soft">How Good Is It?</span>
              <div className="mt-1.5">
                <StarPicker value={v.breakfastRating} onPick={(n) => set({ breakfastRating: n })} label="Breakfast rating" size="text-2xl" />
              </div>
            </div>
          )}
        </>
      )
      break
    case 'shuttle':
      body = (
        <>
          <Field label="Who Runs It">
            <input className={fieldCls} value={v.shuttleName ?? ''} onChange={(e) => set({ shuttleName: e.target.value })} maxLength={60} placeholder="The hotel" />
          </Field>
          <Field label="Phone">
            <input className={fieldCls} inputMode="tel" value={v.shuttlePhone ?? ''} onChange={(e) => set({ shuttlePhone: e.target.value })} maxLength={30} />
          </Field>
        </>
      )
      break
    case 'microwave':
      body = (
        <>
          <Chips<string> options={MICROWAVE} value={v.microwave ?? ''} onChange={(x) => set({ microwave: x })} label="Microwave" />
          {v.microwave === 'hotel' && (
            <Field label="Where">
              <input className={fieldCls} value={v.microwaveWhere ?? ''} onChange={(e) => set({ microwaveWhere: e.target.value })} maxLength={100} placeholder="Lobby, by the elevators" />
            </Field>
          )}
        </>
      )
      break
    case 'fridge':
      body = <Chips<string> options={FRIDGE} value={v.fridge ?? ''} onChange={(x) => set({ fridge: x })} label="Refrigerator" />
      break
    case 'gym':
      body = (
        <>
          <Chips<string> options={GYM} value={v.gym ?? ''} onChange={(x) => set({ gym: x })} label="Gym" />
          {v.gym === 'yes' && (
            <Field label="Equipment">
              <textarea className={fieldCls} rows={3} value={v.gymEquipment ?? ''} onChange={(e) => set({ gymEquipment: e.target.value })} maxLength={300} placeholder="Treadmills, dumbbells" />
            </Field>
          )}
        </>
      )
      break
    case 'pool':
      body = <Chips<string> options={POOL} value={v.pool ?? ''} onChange={(x) => set({ pool: x })} label="Pool" />
      break
    case 'notes':
      body = <textarea aria-label="Notes" className={fieldCls} rows={5} value={v.notes ?? ''} onChange={(e) => set({ notes: e.target.value })} maxLength={2000} />
      break
  }

  return createPortal(
    <div className="fixed inset-0 z-50 flex items-end justify-center bg-black/40" onClick={onClose}>
      <form className={sheetCls} onClick={(e) => e.stopPropagation()} onSubmit={(e) => void submit(owned[detail], e)} aria-label={TITLES[detail]}>
        <h2 className="mb-3 text-lg font-bold">{TITLES[detail]}</h2>
        {body}
        <Button type="submit" disabled={busy} className="mt-5 w-full">
          Save
        </Button>
        <div className="mt-2 flex gap-2">
          <button type="button" onClick={onClose} className="flex-1 rounded-2xl bg-ink/[0.07] py-2.5 text-sm font-semibold text-ink-soft">
            Cancel
          </button>
          {isSet && (
            <button type="button" onClick={() => void submit(cleared)} disabled={busy} className="flex-1 rounded-2xl bg-ink/[0.07] py-2.5 text-sm font-semibold text-ink-soft">
              Clear
            </button>
          )}
        </div>
      </form>
    </div>,
    document.body,
  )
}
