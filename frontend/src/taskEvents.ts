// Tasks changed (DECISIONS.md 465): after a sync brings in new transactions, the task bubble at the top asks again.

const EVENT = 'smoothlife:tasks-changed'

/** Tell every task bubble on screen to ask for its tasks again. */
export function tasksChanged() {
  window.dispatchEvent(new Event(EVENT))
}

/** Call `reload` whenever tasks change. Answers the way to stop. */
export function onTasksChanged(reload: () => void) {
  window.addEventListener(EVENT, reload)
  return () => window.removeEventListener(EVENT, reload)
}
