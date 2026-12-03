import { useCallback, useEffect, useState } from 'react'
import { ApiError, sharedApi, type PersonSharing, type SharingRow } from './api'
import { Switch } from './NotificationSetting'
import { ErrorNotice, smallBtn, smallBtnOn } from './ui'

/** Where your share with them stands, in a few words. */
const mineState: Record<NonNullable<SharingRow['mine']>, string> = {
  requested: 'Waiting for them to accept',
  accepted: 'Shared',
  declined: 'They said no',
}

/**
 * What you and a linked person share besides money (DECISIONS.md 335). Everything starts off. You turn on what you
 * share and they accept or decline it; what they share waits for your yes, and you can hide it again at any time.
 * Money works as it always has while you're linked.
 */
export default function FriendSharing({ friendId, name, onChanged, onSignedOut }: { friendId: string; name: string; onChanged: () => void; onSignedOut: () => void }) {
  const [s, setS] = useState<PersonSharing | null>(null)
  const [busy, setBusy] = useState(false)
  const [error, setError] = useState<string | null>(null)

  const fail = useCallback(
    (e: unknown) => {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(e instanceof Error ? e.message : 'Something went wrong.')
    },
    [onSignedOut],
  )

  useEffect(() => {
    sharedApi.sharing(friendId).then(setS).catch(fail)
  }, [friendId, fail])

  async function run(action: () => Promise<unknown>) {
    setBusy(true)
    setError(null)
    try {
      await action()
      setS(await sharedApi.sharing(friendId))
      onChanged()
    } catch (e) {
      fail(e)
    } finally {
      setBusy(false)
    }
  }

  if (!s?.linked) return error ? <ErrorNotice message={error} /> : null

  return (
    <section aria-labelledby="sharing-h" className="mt-6 rounded-3xl neu p-4 text-sm">
      <h2 id="sharing-h" className="font-semibold">
        Sharing
      </h2>
      <p className="mt-1 text-ink-soft">Nothing is shared until you turn it on and {name} accepts. Money requests work as before.</p>
      {error && <ErrorNotice message={error} />}

      <ul className="mt-3 space-y-3">
        {s.apps.map((a) => (
          <li key={a.app} className="space-y-3">
            {/* What you share with them. */}
            <div className="rounded-2xl neu-inset px-4 py-3">
              <div className="flex items-start gap-3">
                <div className="min-w-0 flex-1">
                  <p id={`share-${a.app}`} className="font-semibold">
                    {a.label}
                  </p>
                  <p className="mt-0.5 text-xs text-ink-soft">{a.about}</p>
                  {a.mine && <p className={`mt-1 text-xs font-medium ${a.mine === 'declined' ? 'text-gold-ink' : 'text-accent'}`}>{mineState[a.mine]}</p>}
                </div>
                <Switch on={!!a.mine} disabled={busy} onClick={() => void run(() => sharedApi.setSharing(friendId, a.app, !a.mine))} labelledBy={`share-${a.app}`} />
              </div>
              {a.mine === 'declined' && (
                <button type="button" disabled={busy} onClick={() => void run(() => sharedApi.setSharing(friendId, a.app, true))} className={`${smallBtn} mt-2 text-accent`}>
                  Ask again
                </button>
              )}
            </div>

            {/* What they share with you. */}
            {a.theirs && (
              <div className="rounded-2xl neu-inset px-4 py-3">
                <p className="font-semibold">
                  {name} {a.theirs === 'requested' ? 'wants to share' : 'shares'} {a.theirsLabel}
                </p>
                <p className="mt-0.5 text-xs text-ink-soft">
                  {a.theirs === 'requested'
                    ? `Accept to see ${a.theirsLabel} alongside yours.`
                    : a.theirs === 'accepted'
                      ? `You can see them. Hide them any time.`
                      : `You said no. ${name} can ask again.`}
                </p>
                <div className="mt-2 flex flex-wrap gap-2">
                  {a.theirs !== 'accepted' && (
                    <button type="button" disabled={busy} onClick={() => void run(() => sharedApi.answerSharing(friendId, a.app, true))} className={smallBtnOn}>
                      {a.theirs === 'requested' ? 'Accept' : 'Show them'}
                    </button>
                  )}
                  {a.theirs !== 'declined' && (
                    <button type="button" disabled={busy} onClick={() => void run(() => sharedApi.answerSharing(friendId, a.app, false))} className={`${smallBtn} text-danger`}>
                      {a.theirs === 'requested' ? 'Decline' : 'Hide'}
                    </button>
                  )}
                </div>
              </div>
            )}
          </li>
        ))}
      </ul>
    </section>
  )
}
