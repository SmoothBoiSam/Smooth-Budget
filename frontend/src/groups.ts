// Long lists in sections (DECISIONS.md 380): by month or by year, newest first, each kept in the list's own order.

export type Section<T> = { key: string; label: string; items: T[] }

function sections<T>(items: T[], keyOf: (t: T) => string, label: (key: string) => string): Section<T>[] {
  const map = new Map<string, T[]>()
  for (const t of items) {
    const k = keyOf(t)
    const list = map.get(k)
    if (list) list.push(t)
    else map.set(k, [t])
  }
  return [...map.entries()].sort(([a], [b]) => (a < b ? 1 : a > b ? -1 : 0)).map(([key, list]) => ({ key, label: label(key), items: list }))
}

/** By the month of a "2026-12-07" date: "December 2026". */
export const byMonth = <T,>(items: T[], day: (t: T) => string) =>
  sections(items, (t) => day(t).slice(0, 7), (k) => new Date(Number(k.slice(0, 4)), Number(k.slice(5, 7)) - 1, 1).toLocaleDateString('en-US', { month: 'long', year: 'numeric' }))

/** By year: "2026". */
export const byYear = <T,>(items: T[], year: (t: T) => number) => sections(items, (t) => String(year(t)), (k) => k)
