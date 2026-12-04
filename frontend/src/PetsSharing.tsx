import { petsApi, type AwayItem, type PetInfo, type PetsOverview, type ShareLevel } from './api'
import { ask } from './confirm'
import { day, speciesIcon, type PetsProps } from './pets'
import { Chips } from './PetsParts'
import { Card, smallBtn, smallBtnOn } from './ui'

// Smooth Pets' sharing (DECISIONS.md 367-369): a pet shared with a linked person, requests to answer, and care that falls
// on a trip handed to someone who can care for the pet.

const levelWord: Record<ShareLevel, string> = { see: 'Can see', care: 'Can care' }

/** Pets people want to share with you: nothing of theirs shows until you accept. */
export function ShareRequests({ o, run, busy }: { o: PetsOverview; run: PetsProps['run']; busy: boolean }) {
  if (o.requests.length === 0) return null
  return (
    <Card title="Shared with you">
      <ul className="divide-y divide-ink/[0.07]">
        {o.requests.map((r) => (
          <li key={r.shareId} className="flex items-center gap-3 px-5 py-3.5 text-sm">
            <span className="w-7 shrink-0">{speciesIcon(r.species)}</span>
            <span className="min-w-0 flex-1">
              <span className="block font-semibold">
                {r.from} wants to share {r.petName}
              </span>
              <span className="block text-xs text-ink-soft">
                {r.level === 'care' ? 'Can care: you could log its care and cover it while they’re away' : 'Can see: its care, log and growth'}
              </span>
            </span>
            <span className="flex shrink-0 gap-2">
              <button type="button" disabled={busy} onClick={() => void run(() => petsApi.answerShare(r.shareId, true))} className={smallBtnOn}>
                Accept
              </button>
              <button type="button" disabled={busy} onClick={() => void run(() => petsApi.answerShare(r.shareId, false))} className={smallBtn}>
                Decline
              </button>
            </span>
          </li>
        ))}
      </ul>
    </Card>
  )
}

/** "Mon, Dec 7" or "Mon, Dec 7 – Thu, Dec 10". */
const span = (a: AwayItem) => (a.from === a.to ? day(a.from) : `${day(a.from)} – ${day(a.to)}`)

/**
 * Before your trips (plan 5.1): care that falls due while you're away and can't be moved to a day you're home, with a
 * button to hand it to someone who can care for those pets.
 */
export function AwayCard({ o, run, busy }: { o: PetsOverview; run: PetsProps['run']; busy: boolean }) {
  if (o.away.length === 0) return null
  return (
    <Card title="Before your trips">
      <ul className="divide-y divide-ink/[0.07]">
        {o.away.map((a) => {
          const pets = o.pets.filter((p) => !p.owner && a.petNames.includes(p.name))
          return (
            <li key={`${a.routineId}:${a.from}`} className="px-5 py-3.5 text-sm">
              <span className="block font-semibold">{a.name}</span>
              <span className="block text-xs text-ink-soft">
                {[a.petNames.join(', '), a.days.length === 1 && a.from === a.to ? null : span(a), a.days.length > 1 ? `due ${a.days.length} times while you’re away` : `due ${day(a.days[0])} while you’re away`]
                  .filter(Boolean)
                  .join(' · ')}
              </span>
              <div className="mt-2.5 flex flex-wrap items-center gap-2">
                {a.assignmentId ? (
                  <>
                    <span className="text-xs font-semibold text-good">{a.assignedTo}’s covering it</span>
                    <button type="button" disabled={busy} onClick={() => void run(() => petsApi.unassign(a.assignmentId!))} className={smallBtn}>
                      Undo
                    </button>
                  </>
                ) : a.carers.length > 0 ? (
                  a.carers.map((c) => (
                    <button key={c.friendId} type="button" disabled={busy} onClick={() => void run(() => petsApi.assign(a.routineId, a.from, a.to, c.friendId))} className={smallBtnOn}>
                      Assign to {c.name}
                    </button>
                  ))
                ) : (
                  <span className="text-xs text-ink-soft">
                    {o.connections.length === 0 ? 'Link someone in People, then share ' : 'Share '}
                    {pets.length === 1 ? (
                      <a href={`#/pets/pet/${pets[0].id}`} className="font-semibold text-accent">
                        {pets[0].name}
                      </a>
                    ) : (
                      'these pets'
                    )}{' '}
                    with them as Can care to hand this off.
                  </span>
                )}
              </div>
            </li>
          )
        })}
      </ul>
    </Card>
  )
}

const statusWord = { requested: 'Waiting for them to accept', accepted: null, declined: 'They declined' } as const

/** Your pet's sharing, one linked person per row: Off, Can see or Can care. */
export function SharingCard({ pet, o, run, busy }: { pet: PetInfo; o: PetsOverview; run: PetsProps['run']; busy: boolean }) {
  async function set(friendId: string, name: string, level: ShareLevel | 'off') {
    if (level === 'care' && !(await ask(`Ask ${name} to care for ${pet.name}? They could log its care, and you could hand them care that falls on your trips.`, { yes: 'Ask' })))
      return
    await run(() => petsApi.sharePet(pet.id, friendId, level === 'off' ? null : level))
  }
  return (
    <Card title="Sharing">
      <div className="p-5 pt-3 text-sm">
        {o.connections.length === 0 ? (
          <p className="text-ink-soft">
            Link someone in{' '}
            <a href="#/friends" className="font-semibold text-accent">
              People
            </a>{' '}
            to share {pet.name} with them.
          </p>
        ) : (
          <>
            <p className="text-ink-soft">Can see: {pet.name}’s care, log and growth. Can care: they can also log care, and take it on while you’re away.</p>
            <ul className="mt-3 space-y-4">
              {o.connections.map((c) => {
                const share = pet.shares?.find((s) => s.friendId === c.friendId)
                const note = share ? statusWord[share.status] : null
                return (
                  <li key={c.friendId}>
                    <span className="block font-semibold">
                      {c.name}
                      {note && <span className={`ml-2 text-xs font-semibold ${share?.status === 'declined' ? 'text-danger' : 'text-gold-ink'}`}>{note}</span>}
                    </span>
                    <Chips
                      label={`Sharing ${pet.name} with ${c.name}`}
                      value={share?.level ?? 'off'}
                      onChange={(v) => !busy && void set(c.friendId, c.name, v)}
                      options={[
                        { value: 'off', label: 'Off' },
                        { value: 'see', label: levelWord.see },
                        { value: 'care', label: levelWord.care },
                      ]}
                    />
                  </li>
                )
              })}
            </ul>
          </>
        )}
      </div>
    </Card>
  )
}

/** A pet someone shares with you: whose, how, and a way to stop seeing it. */
export function SharedByCard({ pet, run, busy }: { pet: PetInfo; run: PetsProps['run']; busy: boolean }) {
  const owner = pet.owner!
  async function stop() {
    if (!owner.shareId) return
    if (await ask(`Stop seeing ${pet.name}? ${owner.name} can share again later.`, { yes: 'Stop', danger: true })) {
      await run(() => petsApi.answerShare(owner.shareId!, false))
      window.location.hash = '#/pets/list'
    }
  }
  return (
    <Card title="Shared with you">
      <div className="p-5 pt-3 text-sm">
        <p>
          {owner.name}’s pet · {levelWord[owner.level]}
        </p>
        <p className="mt-0.5 text-ink-soft">
          {owner.level === 'care'
            ? `You can log ${pet.name}’s care, and ${owner.name} can hand you care that falls on their trips.`
            : `You see ${pet.name}’s care, log and growth.`}
        </p>
        {pet.notes && <p className="mt-3 whitespace-pre-line">{pet.notes}</p>}
        <button type="button" disabled={busy} onClick={() => void stop()} className={`${smallBtn} mt-4 text-danger`}>
          Stop seeing {pet.name}
        </button>
      </div>
    </Card>
  )
}
