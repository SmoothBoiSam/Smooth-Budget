import { useEffect, useState, type ReactNode } from 'react'
import { api, type HomeApps } from './api'
import { icons } from './icons'
import { Switch } from './NotificationSetting'

// Settings → Home screen (DECISIONS.md 423): Home's app widgets in the order you want, and the ones you'd rather not
// see. Quests, the wide widget at the top, always shows. A hidden app's pages still open from its tasks and links.

const APP_INFO: Record<string, { title: string; icon: ReactNode }> = {
  budget: { title: 'Budget', icon: icons.budgetApp },
  pets: { title: 'Pets', icon: icons.pets },
  days: { title: 'Days', icon: icons.days },
  flights: { title: 'Flights', icon: icons.plane },
}

export default function HomeAppsSetting() {
  const [apps, setApps] = useState<HomeApps | null>(null)
  const [error, setError] = useState<string | null>(null)

  useEffect(() => {
    let live = true
    api
      .homeApps()
      .then((a) => live && setApps(a))
      .catch(() => live && setError('Couldn’t load your Home screen.'))
    return () => {
      live = false
    }
  }, [])

  async function save(next: HomeApps) {
    const before = apps
    setApps(next)
    setError(null)
    try {
      setApps(await api.setHomeApps(next))
    } catch {
      setApps(before)
      setError('Couldn’t save that. Try again.')
    }
  }

  function move(id: string, by: -1 | 1) {
    if (!apps) return
    const order = [...apps.order]
    const i = order.indexOf(id)
    const j = i + by
    if (i < 0 || j < 0 || j >= order.length) return
    ;[order[i], order[j]] = [order[j], order[i]]
    void save({ ...apps, order })
  }

  function toggle(id: string) {
    if (!apps) return
    const hidden = apps.hidden.includes(id) ? apps.hidden.filter((x) => x !== id) : [...apps.hidden, id]
    void save({ ...apps, hidden })
  }

  if (!apps) return <p className="px-5 py-4 text-sm text-ink-soft">{error ?? 'Loading…'}</p>
  return (
    <div>
      <p className="px-5 pt-3.5 text-xs text-ink-soft">Home shows Quests first, then these apps, two to a row. Hide one you don’t use, and show it again here any time.</p>
      <ul className="mt-2 divide-y divide-ink/[0.07]" aria-label="Home’s apps">
        {apps.order.map((id, i) => {
          const info = APP_INFO[id]
          if (!info) return null
          const shown = !apps.hidden.includes(id)
          return (
            <li key={id} className="flex items-center gap-3 px-5 py-2.5">
              <span className={`w-7 shrink-0 ${shown ? '' : 'opacity-40'}`}>{info.icon}</span>
              <p id={`home-app-${id}`} className={`min-w-0 flex-1 truncate text-sm ${shown ? '' : 'text-ink-soft'}`}>
                {info.title}
              </p>
              <span className="flex gap-1">
                <MoveButton label={`Move ${info.title} up`} disabled={i === 0} onClick={() => move(id, -1)} up />
                <MoveButton label={`Move ${info.title} down`} disabled={i === apps.order.length - 1} onClick={() => move(id, 1)} />
              </span>
              <Switch on={shown} onClick={() => toggle(id)} labelledBy={`home-app-${id}`} small />
            </li>
          )
        })}
      </ul>
      {error && (
        <p role="status" className="px-5 pb-3 text-xs text-danger">
          {error}
        </p>
      )}
    </div>
  )
}

function MoveButton({ label, disabled, onClick, up }: { label: string; disabled: boolean; onClick: () => void; up?: boolean }) {
  return (
    <button
      type="button"
      aria-label={label}
      disabled={disabled}
      onClick={onClick}
      className="grid size-8 place-items-center rounded-full neu-sm text-ink-soft disabled:opacity-30"
    >
      <svg viewBox="0 0 16 16" className={`size-4 ${up ? '' : 'rotate-180'}`} aria-hidden>
        <path d="M4 10l4-4 4 4" fill="none" stroke="currentColor" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" />
      </svg>
    </button>
  )
}
