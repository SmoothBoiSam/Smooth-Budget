import { useCallback, useEffect, useState } from 'react'
import { ApiError, petsApi, type CareLogEntry, type CarePlan, type PetInfo, type PetOwner, type PetsOverview, type Species } from './api'
import { icons } from './icons'
import { useResume } from './offline'

// Smooth Pets' shared pieces (DECISIONS.md 340): the overview hook and the words and numbers its pages show.

export const PETS_BACK = { href: '#/pets', label: 'Pets' }

// The last overview, so moving between the Pets pages shows it at once while the fresh one loads.
let cache: PetsOverview | null = null

const message = (e: unknown) => (e instanceof Error ? e.message : 'Something went wrong.')

/** The Pets overview, loaded and kept fresh, and run() for a change (its answer is the new overview). */
export function usePets(onSignedOut: () => void) {
  const [data, setData] = useState<PetsOverview | null>(cache)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const load = useCallback(() => {
    petsApi
      .overview()
      .then((o) => {
        cache = o
        setData(o)
        setError(null)
      })
      .catch((e: unknown) => {
        if (e instanceof ApiError && e.status === 401) return onSignedOut()
        setError(message(e))
      })
  }, [onSignedOut])
  useEffect(load, [load])
  useResume(load)
  const run = useCallback(
    async (change: () => Promise<PetsOverview>) => {
      setBusy(true)
      try {
        const o = await change()
        cache = o
        setData(o)
        setError(null)
        return true
      } catch (e) {
        if (e instanceof ApiError && e.status === 401) onSignedOut()
        else setError(message(e))
        return false
      } finally {
        setBusy(false)
      }
    },
    [onSignedOut],
  )
  return { data, error, busy, run, load }
}

// ---- Shared bits ----

/** "Sat, Nov 21". */
export function day(iso: string) {
  const [y, m, d] = iso.split('-').map(Number)
  return new Date(y, m - 1, d).toLocaleDateString('en-US', { weekday: 'short', month: 'short', day: 'numeric' })
}

export const speciesIcon = (s: Species | undefined) => (s === 'cat' ? icons.cat : s === 'snake' ? icons.snake : icons.pets)
export const speciesName: Record<Species, string> = { cat: 'Cat', dog: 'Dog', snake: 'Snake', other: 'Other' }

/** Pounds for cats and dogs, grams for the rest (DECISIONS.md 340). */
export const usesPounds = (s: Species | undefined) => s === 'cat' || s === 'dog'
const GRAMS_PER_POUND = 453.59237
export function weightText(grams: number, s: Species | undefined) {
  return usesPounds(s) ? `${(grams / GRAMS_PER_POUND).toFixed(1)} lb` : `${Math.round(grams).toLocaleString('en-US')} g`
}
export const toGrams = (value: number, s: Species | undefined) => (usesPounds(s) ? value * GRAMS_PER_POUND : value)

/** "4 years old", "7 months old". */
export function age(birthday: string, today: string) {
  const [by, bm, bd] = birthday.split('-').map(Number)
  const [ty, tm, td] = today.split('-').map(Number)
  const months = (ty - by) * 12 + (tm - bm) - (td < bd ? 1 : 0)
  if (months < 12) return `${Math.max(0, months)} ${months === 1 ? 'month' : 'months'} old`
  const years = Math.floor(months / 12)
  return `${years} ${years === 1 ? 'year' : 'years'} old`
}

export const petNames = (o: PetsOverview, ids: string[]) =>
  ids
    .map((id) => o.pets.find((p) => p.id === id)?.name)
    .filter(Boolean)
    .join(', ')

/** Your pet or routine, or one shared with you that you can log (DECISIONS.md 367). */
export const canCare = (x: { owner: PetOwner | null }) => !x.owner || x.owner.level === 'care'

/** The care that's yours to do: your own (unless a connection's covering it) and anything assigned to you. */
export const myCare = (o: PetsOverview) => o.routines.filter((r) => (!r.owner && !r.next.assignedTo) || r.next.assignedToYou)

/** Why the planned day isn't the ideal one (plan 4.1.1), or null when it is. Short: for a list row. Theirs: a shared pet's owner's trips. */
export function aroundTrips(n: CarePlan, short = false, theirs = false) {
  if (n.assignedToYou) return short ? 'Assigned to you' : 'Assigned to you while they’re away'
  if (n.assignedTo) return short ? `${n.assignedTo}’s covering it` : `${n.assignedTo}’s covering it while you’re away`
  const trip = theirs ? 'their trip' : 'your trip'
  if (n.fit === 'Outside') {
    const d = Math.abs(n.daysOutside)
    const off = `${d} ${d === 1 ? 'day' : 'days'} ${n.daysOutside > 0 ? 'late' : 'early'}`
    return short ? `Trips: ${off}` : `Can’t fit around ${trip}s: ${off}`
  }
  if (n.fit === 'NoHomeDay') return 'No home day nearby'
  if (n.fit === 'Maybe') return short ? 'Reserve day' : 'On a reserve day'
  // Moved after a missed day: its label already says so.
  if (n.missed) return null
  if (n.planned && n.planned !== n.ideal) return short ? 'Moved for a trip' : `Planned around ${trip}; ideally ${day(n.ideal)}`
  return null
}

/** What a log entry says: "Feed · Noodle · small rat", "Shed · 41.5 in", "Weight · 10.2 lb". */
export function entryText(e: CareLogEntry, o: PetsOverview) {
  const pet = o.pets.find((p) => p.id === e.petId)
  if (e.kind === 'shed') return ['Shed', e.lengthInches != null ? `${e.lengthInches} in` : null].filter(Boolean).join(' · ')
  if (e.kind === 'weight') return `Weight · ${e.weightGrams != null ? weightText(e.weightGrams, pet?.species) : ''}`
  const routine = o.routines.find((r) => r.id === e.routineId)
  return [routine?.name ?? 'Care', e.prey].filter(Boolean).join(' · ')
}

/** "Don't handle until Thu" (or "until Thu, Dec 11" when it's more than a few days off), while the window is open (DECISIONS.md 364). */
export function handlingText(pet: PetInfo, today: string) {
  if (!pet.noHandleUntil) return null
  const days = (Date.parse(pet.noHandleUntil) - Date.parse(today)) / 86_400_000
  const [y, m, d] = pet.noHandleUntil.split('-').map(Number)
  const when = days <= 6 ? new Date(y, m - 1, d).toLocaleDateString('en-US', { weekday: 'short' }) : day(pet.noHandleUntil)
  return `Don’t handle until ${when}`
}

/** Opens another page of the app. */
export function go(hash: string) {
  window.location.hash = hash
}

export type PetsProps = ReturnType<typeof usePets>

export const fieldCls = 'mt-1 block w-full rounded-xl neu-inset px-3 py-2.5 text-base'
export const labelCls = 'block text-xs font-semibold text-ink-soft'
