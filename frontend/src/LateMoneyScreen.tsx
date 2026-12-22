import { useEffect, useState } from 'react'
import { ApiError, partnerPlanApi, type LateContribution } from './api'
import { formatCents, formatDay } from './format'
import { Button, DateField, ErrorNotice, Loading, Page, PageHeader } from './ui'

// A friend's money that's late (DECISIONS.md 458): is it still coming? "Yes, by" a day counts it toward Left to Spend
// again until then, and her payment by then counts for its month; "No" leaves it out of that month. Opened from Budget's
// task and the push.

const message = (e: unknown) => (e instanceof Error ? e.message : 'Something went wrong.')
const iso = (d: Date) => `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`

export default function LateMoneyScreen({ onSignedOut }: { onSignedOut: () => void }) {
  const [, , arrangementId, month] = window.location.hash.split('?')[0].split('/')
  const [c, setC] = useState<LateContribution | null>(null)
  const [by, setBy] = useState(() => iso(new Date(Date.now() + 7 * 86_400_000)))
  const [limits] = useState(() => ({ min: iso(new Date(Date.now() + 86_400_000)), max: iso(new Date(Date.now() + 60 * 86_400_000)) }))
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [done, setDone] = useState<string | null>(null)

  useEffect(() => {
    partnerPlanApi
      .late(arrangementId, month)
      .then(setC)
      .catch((e) => (e instanceof ApiError && e.status === 401 ? onSignedOut() : setError(message(e))))
  }, [arrangementId, month, onSignedOut])

  async function answer(declined: boolean) {
    setBusy(true)
    setError(null)
    try {
      await partnerPlanApi.answerLate(arrangementId, month, declined ? null : by, declined)
      setDone(declined ? 'Left out of this month.' : `Counted until ${formatDay(by)}.`)
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) onSignedOut()
      else setError(message(e))
    } finally {
      setBusy(false)
    }
  }

  return (
    <Page>
      <PageHeader title="Still Coming?" back={{ href: '#/home', label: 'Budget' }} />
      {error && <ErrorNotice message={error} />}
      {!c && !error && <Loading label="Loading" />}
      {c && (
        <section className="neu mt-6 rounded-3xl p-5">
          <p className="text-lg font-bold">
            Is {c.friendName}’s {formatCents(c.missingCents)} for {c.categoryName} still coming?
          </p>
          <p className="mt-1 text-sm text-ink-soft">
            {c.monthLabel}’s, expected by {formatDay(c.dueBy)}.{c.askedBefore ? ' It didn’t come by the day you said.' : ''}
          </p>
          {done ? (
            <p className="mt-4 text-sm font-semibold text-good">{done}</p>
          ) : (
            <>
              <label className="mt-4 block text-sm font-semibold">
                Coming by
                <span className="mt-1 block">
                  <DateField label="Coming by" placeholder="Pick a day" value={by} min={limits.min} max={limits.max} onChange={setBy} />
                </span>
              </label>
              <Button className="mt-4" disabled={busy || !by} onClick={() => void answer(false)}>
                Yes, by {by ? formatDay(by) : '…'}
              </Button>
              <Button className="mt-2" kind="secondary" disabled={busy} onClick={() => void answer(true)}>
                No, Not This Month
              </Button>
            </>
          )}
        </section>
      )}
    </Page>
  )
}
