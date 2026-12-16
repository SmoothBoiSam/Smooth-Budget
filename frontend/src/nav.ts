import { useEffect } from 'react'

/**
 * The back pills (DECISIONS.md 337). There are no tab bars: Home (at the bare address) lists the apps, each app's home
 * page ends in a row for each of its parts, and every page has a pill back up a level.
 */
export const HOME_BACK = { href: '#/', label: 'Home' }
export const QUESTS_BACK = { href: '#/quests', label: 'Quests' }
export const FLIGHTS_BACK = { href: '#/flights', label: 'Flights' }
/** Back to Budget's home page (#/home, kept from when it was Budget's Home tab). */
export const BUDGET_BACK = { href: '#/home', label: 'Budget' }
/** Back to Settings (#/more): People, appearance, notifications and your account, for the whole app. */
export const SETTINGS_BACK = { href: '#/more', label: 'Settings' }

// Where you came from (DECISIONS.md 381): the pages you went through to get here, so a back button can return to the
// page that sent you when that isn't the page's usual parent (a task on Home opening a pet's care, say). Kept for the tab.

const TRAIL = 'nav.trail'
const TITLES = 'nav.titles'
const PARENTS = 'nav.parents'

function read<T>(key: string, fallback: T): T {
  try {
    const v = sessionStorage.getItem(key)
    return v ? (JSON.parse(v) as T) : fallback
  } catch {
    return fallback
  }
}
function write(key: string, value: unknown) {
  try {
    sessionStorage.setItem(key, JSON.stringify(value))
  } catch {
    // private browsing: back buttons keep their usual pages
  }
}

/** "#/" for Home however it's written. */
export const normal = (hash: string) => (hash === '' || hash === '#' ? '#/' : hash)
const here = () => normal(window.location.hash)

let trail = read<string[]>(TRAIL, [])
const titles = read<Record<string, string>>(TITLES, {})
const parents = read<Record<string, string>>(PARENTS, {})

/** Going to the page before this one is going back: it comes off the trail. Anywhere else goes on it. */
function visit(hash: string) {
  if (trail[trail.length - 1] === hash) return
  trail = trail.length >= 2 && trail[trail.length - 2] === hash ? trail.slice(0, -1) : [...trail, hash].slice(-40)
  write(TRAIL, trail)
}

/**
 * Goes on to `hash` in place of this page, which comes off the trail, so no back button returns to it: a page that only
 * sends you on, or a form that's done. `skip` takes earlier pages off too (the steps that led to the form).
 */
export function redirect(hash: string, skip: (h: string) => boolean = () => false) {
  const h = here()
  while (trail.length > 1 && (trail[trail.length - 1] === h || skip(trail[trail.length - 1]))) trail = trail.slice(0, -1)
  write(TRAIL, trail)
  window.location.replace(hash)
}

/** Starts following the address. Call once, before the app first draws. */
export function followNavigation() {
  visit(here())
  window.addEventListener('hashchange', () => visit(here()))
}

/** Remembers what this page is called, for a back button on the next page. */
export function rememberTitle(title: string) {
  const h = here()
  if (titles[h] === title) return
  titles[h] = title
  write(TITLES, titles)
}

/** Remembers this page's usual back button, so coming back up from it to its parent is never taken for a detour. */
export function rememberParent(href: string) {
  const h = here()
  if (parents[h] === normal(href)) return
  parents[h] = normal(href)
  write(PARENTS, parents)
}

/**
 * The page that sent you here and what it's called, when known. Not one of this page's own pages (one whose back button
 * comes here): from those you came back up, not over.
 */
export function cameFrom(): { href: string; label: string } | null {
  const h = here()
  if (trail.length < 2 || trail[trail.length - 1] !== h) return null
  const from = trail[trail.length - 2]
  if (parents[from] === h) return null
  return titles[from] ? { href: from, label: titles[from] } : null
}

/** Remembers what this page is called, so the next page's back button can name it (DECISIONS.md 381). */
export function usePageTitle(title: string | null) {
  useEffect(() => {
    if (title) rememberTitle(title)
  }, [title])
}
