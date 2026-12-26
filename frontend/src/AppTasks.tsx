import { useEffect, useRef, useState } from 'react'
import { createPortal } from 'react-dom'
import { lifeApi, mine, type LifeTask } from './api'
import { icons, taskIcon } from './icons'
import { CountBubble, Row, Rows } from './ui'
import { onTasksChanged } from './taskEvents'

/**
 * An app's tasks, at the top right of its home page (DECISIONS.md 351): a round button with the tasks icon and how many
 * are waiting, shown only while something is. It opens that app's tasks in a sheet, right there, each one a tap from where
 * it's done, so you never have to go back to Home to find them. The count matches the app's widget on Home.
 */
export function AppTasks({ source, name }: { source: string; name: string }) {
  const [tasks, setTasks] = useState<LifeTask[] | null>(null)
  const [open, setOpen] = useState(false)
  const close = useRef<HTMLButtonElement>(null)

  useEffect(() => {
    const load = () =>
      void lifeApi
        .tasks()
        .then(setTasks)
        .catch(() => undefined) // no button until they load
    load()
    // Again after a sync brings in something new (an instant update's transactions to review), so the bubble shows it.
    return onTasksChanged(load)
  }, [])

  useEffect(() => {
    if (!open) return
    close.current?.focus()
    const onKey = (e: KeyboardEvent) => e.key === 'Escape' && setOpen(false)
    window.addEventListener('keydown', onKey)
    return () => window.removeEventListener('keydown', onKey)
  }, [open])

  const todo = tasks?.filter((t) => t.status === 'todo' && mine(t) && t.source === source) ?? []
  const count = todo.reduce((n, t) => n + Math.max(t.count, 1), 0)
  if (count === 0) return null

  return (
    <>
      <button
        type="button"
        onClick={() => setOpen(true)}
        aria-haspopup="dialog"
        aria-label={`${name} tasks, ${count} to do`}
        title={`${name} tasks`}
        className="neu-sm relative grid size-10 shrink-0 place-items-center rounded-full"
      >
        <span className="size-7">{icons.tasks}</span>
        <span className="absolute -top-1 -right-1">
          <CountBubble n={count} small />
        </span>
      </button>
      {/* On the page's body: a page that moves (Budget's pull to sync) would otherwise draw over the sheet. */}
      {open &&
        createPortal(
          <div className="fixed inset-0 z-30 flex items-end justify-center bg-slate-900/40" onClick={() => setOpen(false)}>
            <div
              role="dialog"
              aria-modal="true"
              aria-labelledby="app-tasks-h"
              onClick={(e) => e.stopPropagation()}
              className="max-h-[80vh] w-full max-w-md overflow-y-auto rounded-t-3xl bg-surface p-5 pb-[max(1.25rem,env(safe-area-inset-bottom))]"
            >
              <div className="flex items-center justify-between gap-3">
                <h2 id="app-tasks-h" className="text-lg font-semibold">
                  {name} tasks
                </h2>
                <button ref={close} type="button" onClick={() => setOpen(false)} className="rounded-full bg-ink/[0.07] px-3 py-1.5 text-xs font-semibold">
                  Close
                </button>
              </div>
              {/* Tapping one opens where it's done; the sheet closes behind it. */}
              <div className="mt-3 rounded-3xl neu" onClick={() => setOpen(false)}>
                <Rows>
                  {todo.map((t) => (
                    <Row key={t.key} icon={taskIcon(t)} label={<span className="font-semibold">{t.title}</span>} hint={t.detail ?? undefined} badge={t.count} href={t.link} />
                  ))}
                </Rows>
              </div>
            </div>
          </div>,
          document.body,
        )}
    </>
  )
}
