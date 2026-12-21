import type { ReactNode } from 'react'
import { petsApi, type CareLogEntry, type CareRoutineInfo, type PetsOverview } from './api'
import { ask } from './confirm'
import { icons } from './icons'
import { aroundTrips, canCare, day, entryText, labelCls, petNames, speciesIcon, type PetsProps } from './pets'
import { Row, smallBtn, smallBtnOn } from './ui'

const outcomeWord = { done: null, refused: 'Refused', skipped: 'Skipped' } as const

/** A log entry as a row; tapping it offers to remove it (to undo a mistaken tap). */
export function LogRow({ e, o, run, showPet = true }: { e: CareLogEntry; o: PetsOverview; run: PetsProps['run']; showPet?: boolean }) {
  const pet = o.pets.find((p) => p.id === e.petId)
  const routine = o.routines.find((r) => r.id === e.routineId)
  const who = showPet ? pet?.name ?? (routine ? petNames(o, routine.petIds) : '') : ''
  const outcome = outcomeWord[e.outcome]
  // On a pet shared with you, only what you logged is yours to remove (DECISIONS.md 368).
  const theirs = !!(pet?.owner ?? routine?.owner)
  return (
    <Row
      icon={e.kind === 'care' ? icons.care : speciesIcon(pet?.species)}
      label={
        <span>
          <span className="font-semibold">{entryText(e, o)}</span>
          {outcome && <span className={`ml-2 text-xs font-semibold ${e.outcome === 'refused' ? 'text-danger' : 'text-ink-soft'}`}>{outcome}</span>}
        </span>
      }
      hint={[day(e.on), who, e.by ? `by ${e.by}` : null, e.notes].filter(Boolean).join(' · ')}
      onClick={
        theirs && !e.byYou
          ? undefined
          : () =>
              void ask(`Remove this entry (${entryText(e, o)}, ${day(e.on)}) from the log?`, { yes: 'Remove', danger: true }).then(
                (ok) => ok && run(() => petsApi.deleteLog(e.id)),
              )
      }
    />
  )
}

/** One routine with its next date. Due or overdue, a Done button logs it straight away. */
export function CareItem({ r, o, run, busy }: { r: CareRoutineInfo; o: PetsOverview; run: PetsProps['run']; busy: boolean }) {
  const firstPet = o.pets.find((p) => p.id === r.petIds[0])
  const due = r.next.daysUntil <= 0
  const note = aroundTrips(r.next, true, !!r.owner)
  const when = r.next.planned ? day(r.next.planned) : 'No date'
  const whose = r.owner ? `${r.owner.name}’s ${petNames(o, r.petIds)}` : petNames(o, r.petIds)
  return (
    <li className="flex items-center gap-3 px-5 py-3.5 text-sm">
      <a href={`#/pets/routine/${r.id}`} className="flex min-w-0 flex-1 items-center gap-3">
        <span className="w-7 shrink-0">{firstPet ? speciesIcon(firstPet.species) : icons.care}</span>
        <span className="min-w-0 flex-1">
          <span className="block font-semibold">{r.name}</span>
          <span className="mt-0.5 block truncate text-xs text-ink-soft">{[whose, r.next.retry ? 'Trying again' : null, note].filter(Boolean).join(' · ')}</span>
          {/* Due: the status on its own line, so a long one never squeezes the name. */}
          {due && <span className={`mt-0.5 block text-xs font-semibold ${r.next.daysUntil < 0 ? 'text-danger' : 'text-gold-ink'}`}>{r.next.label}</span>}
        </span>
        {!due && (
          <span className="shrink-0 text-right text-xs font-semibold text-ink-soft">
            <span className="block">{r.next.label}</span>
            <span className="block font-normal">{when}</span>
          </span>
        )}
      </a>
      {due && canCare(r) && (
        <button
          type="button"
          disabled={busy}
          onClick={() => void run(() => petsApi.log({ routineId: r.id, kind: 'care', on: o.today, outcome: 'done' }))}
          className={smallBtnOn}
          aria-label={`Mark ${r.name} done`}
        >
          Done
        </button>
      )}
    </li>
  )
}

export function Field({ label, children }: { label: string; children: ReactNode }) {
  return (
    <label className="mt-4 block first:mt-0">
      <span className={labelCls}>{label}</span>
      {children}
    </label>
  )
}

export function Chips<T extends string>({ options, value, onChange, label }: { options: { value: T; label: string }[]; value: T; onChange: (v: T) => void; label: string }) {
  return (
    <div role="radiogroup" aria-label={label} className="mt-1.5 flex flex-wrap gap-2">
      {options.map((o) => (
        <button key={o.value} type="button" role="radio" aria-checked={o.value === value} onClick={() => onChange(o.value)} className={o.value === value ? smallBtnOn : smallBtn}>
          {o.label}
        </button>
      ))}
    </div>
  )
}
