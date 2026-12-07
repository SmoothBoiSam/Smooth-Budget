import { useEffect, useState, type FormEvent } from 'react'
import { petsApi, type PetInfo, type PetsOverview, type Species } from './api'
import { ask } from './confirm'
import { icons } from './icons'
import { HOME_BACK } from './nav'
import { age, canCare, day, entryText, fieldCls, go, handlingText, labelCls, myCare, PETS_BACK, speciesIcon, speciesName, toGrams, usePets, usesPounds, weightText, type PetsProps } from './pets'
import { CareItem, Chips, Field, LogRow } from './PetsParts'
import { RoutineScreen } from './PetsRoutine'
import { Button, Card, DateField, ErrorNotice, GearLink, Loading, Page, PageHeader, Row, Rows, Sections, smallBtn, smallBtnOn } from './ui'
import { byMonth } from './groups'
import { AppTasks } from './AppTasks'
import { GrowthCard, GuideCard, HandlingNote, ImportScreen } from './PetsGrowth'
import { AwayCard, ShareRequests, SharedByCard, SharingCard } from './PetsSharing'

function Status({ error, data, onRetry }: { error: string | null; data: PetsOverview | null; onRetry: () => void }) {
  if (error) return <div className="mt-6">{<ErrorNotice message={error} onRetry={data ? undefined : onRetry} />}</div>
  return data ? null : <Loading shape="list" />
}

// ---- Pages ----

/**
 * Smooth Pets (Smooth Life plan 5.1, DECISIONS.md 340): its own pages under #/pets. Its home page shows what's up next
 * (planned on days you're home, from your trips) and opens Pets, Care and the Log.
 */
export default function PetsApp({ onSignedOut }: { onSignedOut: () => void }) {
  // The app's route stays 'pets' from page to page, so this follows the address itself.
  const [hash, setHash] = useState(window.location.hash)
  useEffect(() => {
    const onHash = () => setHash(window.location.hash)
    window.addEventListener('hashchange', onHash)
    return () => window.removeEventListener('hashchange', onHash)
  }, [])
  const [page, id] = hash.replace(/^#\/pets\/?/, '').split(/[/?]/)
  const pets = usePets(onSignedOut)
  if (page === 'list') return <PetList {...pets} />
  if (page === 'pet' && id) return <PetScreen key={id} id={id} {...pets} />
  if (page === 'care') return <CareList {...pets} />
  if (page === 'routine' && id) return <RoutineScreen key={id} id={id} {...pets} />
  if (page === 'log') return <LogScreen {...pets} />
  if (page === 'import' && id) return <ImportScreen key={id} id={id} {...pets} />
  if (page === 'settings') return <PetsSettings {...pets} />
  return <PetsHome {...pets} />
}

function PetsHome({ data, error, busy, run, load }: PetsProps) {
  // Yours to do: your own care (less what a connection's covering) and care assigned to you (DECISIONS.md 369).
  const mine = data ? myCare(data) : []
  const due = mine.filter((r) => r.next.daysUntil <= 0)
  const overdue = due.filter((r) => r.next.daysUntil < 0).length
  // What's due, then anything in the next three days; at least the next one.
  const soon = mine.filter((r) => r.next.daysUntil <= 3)
  const upNext = soon.length > 0 ? soon.slice(0, 6) : mine.slice(0, 1)
  const ownRoutines = data?.routines.filter((r) => !r.owner).length ?? 0
  const last = data?.log[0]
  return (
    <Page>
      <PageHeader
        title="Pets"
        back={HOME_BACK}
        action={
          <span className="flex items-center gap-3">
            <AppTasks source="pets" name="Pets" />
            <GearLink href="#/pets/settings" label="Pets settings" />
          </span>
        }
      />
      <Status error={error} data={data} onRetry={load} />
      {data && data.pets.length === 0 && (
        <Card>
          <div className="p-5 text-sm">
            <p>Add your pets, then the care they need. Pets plans each thing on a day you’re home, around the trips on your schedule.</p>
            <a href="#/pets/pet/new" className="mt-4 block">
              <Button>Add a pet</Button>
            </a>
          </div>
        </Card>
      )}
      {data && <ShareRequests o={data} run={run} busy={busy} />}
      {data && upNext.length > 0 && (
        <Card title="Up next">
          <ul className="divide-y divide-ink/[0.07]">
            {upNext.map((r) => (
              <CareItem key={r.id} r={r} o={data} run={run} busy={busy} />
            ))}
          </ul>
        </Card>
      )}
      {data && <AwayCard o={data} run={run} busy={busy} />}
      {data && (
        <Card>
          <Rows>
            <Row icon={icons.pets} label={<span className="font-semibold">Pets</span>} hint={data.pets.map((p) => p.name).join(', ') || 'Add your pets'} href="#/pets/list" />
            <Row
              icon={icons.care}
              badge={due.length}
              label={<span className="font-semibold">Care</span>}
              hint={
                ownRoutines === 0 && data.routines.length === 0
                  ? 'Litter, nails, feeding, the vet'
                  : `${ownRoutines} ${ownRoutines === 1 ? 'routine' : 'routines'}${overdue ? ` · ${overdue} overdue` : ''}`
              }
              href="#/pets/care"
            />
            <Row icon={icons.log} label={<span className="font-semibold">Log</span>} hint={last ? `${entryText(last, data)} · ${day(last.on)}` : 'Everything done, refused or noted'} href="#/pets/log" />
          </Rows>
        </Card>
      )}
    </Page>
  )
}

function PetRows({ pets, today }: { pets: PetInfo[]; today: string }) {
  return (
    <Rows>
      {pets.map((p) => (
        <Row
          key={p.id}
          icon={speciesIcon(p.species)}
          label={<span className="font-semibold">{p.name}</span>}
          hint={[
            p.owner ? `${p.owner.name}’s` : null,
            speciesName[p.species],
            p.birthday ? age(p.birthday, today) : null,
            p.weightGrams != null ? weightText(p.weightGrams, p.species) : null,
            handlingText(p, today),
          ]
            .filter(Boolean)
            .join(' · ')}
          href={`#/pets/pet/${p.id}`}
        />
      ))}
    </Rows>
  )
}

function PetList({ data, error, load }: PetsProps) {
  const own = data?.pets.filter((p) => !p.owner) ?? []
  const shared = data?.pets.filter((p) => p.owner) ?? []
  return (
    <Page>
      <PageHeader title="Your pets" back={PETS_BACK} />
      <Status error={error} data={data} onRetry={load} />
      {data && (
        <>
          {own.length > 0 && (
            <Card>
              <PetRows pets={own} today={data.today} />
            </Card>
          )}
          {shared.length > 0 && (
            <Card title="Shared with you">
              <PetRows pets={shared} today={data.today} />
            </Card>
          )}
          <a href="#/pets/pet/new" className="mt-6 block">
            <Button kind={own.length ? 'secondary' : 'primary'}>Add a pet</Button>
          </a>
        </>
      )}
    </Page>
  )
}

function PetScreen({ id, data, error, busy, run, load }: PetsProps & { id: string }) {
  const isNew = id === 'new'
  const pet: PetInfo | undefined = data?.pets.find((p) => p.id === id)
  const [name, setName] = useState(pet?.name ?? '')
  const [species, setSpecies] = useState<Species>(pet?.species ?? 'cat')
  const [birthday, setBirthday] = useState(pet?.birthday ?? '')
  const [notes, setNotes] = useState(pet?.notes ?? '')
  const [noHandle, setNoHandle] = useState(pet?.noHandleDays != null ? String(pet.noHandleDays) : '')
  const [loaded, setLoaded] = useState(isNew || !!pet)
  // Arriving straight at a pet's address, the form fills in once the overview loads.
  if (!loaded && pet) {
    setLoaded(true)
    setName(pet.name)
    setSpecies(pet.species)
    setBirthday(pet.birthday ?? '')
    setNotes(pet.notes ?? '')
    setNoHandle(pet.noHandleDays != null ? String(pet.noHandleDays) : '')
  }

  if (data && !isNew && !pet)
    return (
      <Page>
        <PageHeader title="Pet" back={{ href: '#/pets/list', label: 'Your pets' }} />
        <p className="mt-6 rounded-2xl neu-inset px-4 py-3 text-sm text-ink-soft">That pet isn’t on your list anymore.</p>
      </Page>
    )

  async function save(e: FormEvent) {
    e.preventDefault()
    // Blank: the usual for the kind of pet (DECISIONS.md 364).
    const days = species === 'snake' && noHandle.trim() !== '' ? Number(noHandle) : null
    const input = { name, species, birthday: birthday || null, notes: notes.trim() || null, noHandleDays: days }
    if (isNew) {
      if (await run(() => petsApi.addPet(input))) go('#/pets/list')
    } else await run(() => petsApi.updatePet(id, input))
  }

  async function remove() {
    if (!pet) return
    if (!(await ask(`Delete ${pet.name}, their care log, and routines that are only for them?`, { yes: 'Delete', danger: true }))) return
    if (await run(() => petsApi.deletePet(pet.id))) go('#/pets/list')
  }

  const routines = data && pet ? data.routines.filter((r) => r.petIds.includes(pet.id)) : []
  const entries = data && pet ? data.log.filter((l) => l.petId === pet.id).slice(0, 10) : []
  return (
    <Page>
      <PageHeader
        title={isNew ? 'Add a pet' : (pet?.name ?? 'Pet')}
        sub={[pet?.owner ? `${pet.owner.name}’s` : null, pet?.birthday && data ? age(pet.birthday, data.today) : null].filter(Boolean).join(' · ') || undefined}
        back={{ href: '#/pets/list', label: 'Your pets' }}
      />
      <Status error={error} data={data} onRetry={load} />
      {data && pet && (
        <>
          <HandlingNote pet={pet} today={data.today} />
          {routines.length > 0 && (
            <Card title="Care">
              <ul className="divide-y divide-ink/[0.07]">
                {routines.map((r) => (
                  <CareItem key={r.id} r={r} o={data} run={run} busy={busy} />
                ))}
              </ul>
            </Card>
          )}
          <GuideCard pet={pet} run={run} busy={busy} />
          {canCare(pet) && <QuickLog pet={pet} today={data.today} run={run} busy={busy} />}
          <GrowthCard pet={pet} />
          {entries.length > 0 && (
            <Card title="Recent">
              <Rows>
                {entries.map((e) => (
                  <LogRow key={e.id} e={e} o={data} run={run} showPet={false} />
                ))}
              </Rows>
            </Card>
          )}
        </>
      )}
      {data && pet && !pet.owner && <SharingCard pet={pet} o={data} run={run} busy={busy} />}
      {pet?.owner && <SharedByCard pet={pet} run={run} busy={busy} />}
      {(isNew || (pet && !pet.owner)) && (
        <Card title={isNew ? undefined : 'Details'}>
          <form onSubmit={(e) => void save(e)} className="p-5">
            <Field label="Name">
              <input value={name} onChange={(e) => setName(e.target.value)} maxLength={60} required className={fieldCls} />
            </Field>
            <div className="mt-4">
              <span className={labelCls}>Kind</span>
              <Chips
                label="Kind"
                value={species}
                onChange={setSpecies}
                options={(['cat', 'dog', 'snake', 'other'] as Species[]).map((s) => ({ value: s, label: speciesName[s] }))}
              />
            </div>
            <div className="mt-4">
              <span className={labelCls}>Birthday (or about when)</span>
              <div className="mt-1 flex">
                <DateField label="Birthday" placeholder="Not set" value={birthday} max={data?.today} onChange={setBirthday} />
              </div>
            </div>
            {species === 'snake' && (
              <Field label="Don’t handle for this many days after a feed">
                <input
                  value={noHandle}
                  onChange={(e) => setNoHandle(e.target.value.replace(/D/g, '').slice(0, 2))}
                  inputMode="numeric"
                  placeholder={`${pet?.noHandleDefault ?? 2} (the usual)`}
                  className={fieldCls}
                />
              </Field>
            )}
            <Field label="Notes">
              <textarea value={notes} onChange={(e) => setNotes(e.target.value)} maxLength={500} rows={2} className={fieldCls} />
            </Field>
            <Button type="submit" disabled={busy || !name.trim()} className="mt-5">
              {isNew ? 'Add' : 'Save'}
            </Button>
            {pet && (
              <button type="button" onClick={() => void remove()} disabled={busy} className={`${smallBtn} mt-4 text-danger`}>
                Delete {pet.name}
              </button>
            )}
          </form>
        </Card>
      )}
    </Page>
  )
}

/** Log a weight (any pet) or a shed (snakes) without leaving the pet. */
function QuickLog({ pet, today, run, busy }: { pet: PetInfo; today: string; run: PetsProps['run']; busy: boolean }) {
  const [kind, setKind] = useState<'weight' | 'shed' | null>(null)
  const [value, setValue] = useState('')
  const [on, setOn] = useState(today)
  const unit = usesPounds(pet.species) ? 'lb' : 'g'

  async function save(e: FormEvent) {
    e.preventDefault()
    const n = value.trim() ? Number(value) : null
    if (n != null && !(n >= 0)) return
    const ok = await run(() =>
      petsApi.log(
        kind === 'weight'
          ? { kind: 'weight', petId: pet.id, on, weightGrams: n == null ? null : Math.round(toGrams(n, pet.species) * 10) / 10 }
          : { kind: 'shed', petId: pet.id, on, lengthInches: n },
      ),
    )
    if (ok) {
      setKind(null)
      setValue('')
    }
  }

  const facts = [
    pet.weightGrams != null && pet.weighedOn ? `${weightText(pet.weightGrams, pet.species)} on ${day(pet.weighedOn)}` : null,
    pet.lastShed ? `Last shed ${day(pet.lastShed)}` : null,
  ].filter(Boolean)
  return (
    <Card title="Log">
      <div className="p-5 text-sm">
        {facts.length > 0 && <p className="text-center text-ink-soft">{facts.join(' · ')}</p>}
        <div className={`flex flex-wrap justify-center gap-2 ${facts.length ? 'mt-3' : ''}`}>
          <button type="button" onClick={() => setKind(kind === 'weight' ? null : 'weight')} className={kind === 'weight' ? smallBtnOn : smallBtn}>
            Weight
          </button>
          {pet.species === 'snake' && (
            <button type="button" onClick={() => setKind(kind === 'shed' ? null : 'shed')} className={kind === 'shed' ? smallBtnOn : smallBtn}>
              Shed
            </button>
          )}
          {!pet.owner && (
            <a href={`#/pets/import/${pet.id}`} className={smallBtn}>
              Import history
            </a>
          )}
        </div>
        {kind && (
          <form onSubmit={(e) => void save(e)} className="mt-3">
            <div className="flex gap-3">
              <label className="min-w-0 flex-1">
                <span className={labelCls}>{kind === 'weight' ? `Weight (${unit})` : 'Length (inches, optional)'}</span>
                <input
                  value={value}
                  onChange={(e) => setValue(e.target.value)}
                  inputMode="decimal"
                  required={kind === 'weight'}
                  className={fieldCls}
                />
              </label>
              <div className="min-w-0 flex-1">
                <span className={labelCls}>On</span>
                <div className="mt-1 flex">
                  <DateField label="Date" placeholder="Today" value={on} max={today} onChange={(v) => setOn(v || today)} />
                </div>
              </div>
            </div>
            <Button type="submit" disabled={busy} className="mt-3">
              Save {kind}
            </Button>
          </form>
        )}
      </div>
    </Card>
  )
}

function CareList({ data, error, busy, run, load }: PetsProps) {
  const own = data?.routines.filter((r) => !r.owner) ?? []
  const shared = data?.routines.filter((r) => r.owner) ?? []
  return (
    <Page>
      <PageHeader title="Care" sub="Planned on days you’re home" back={PETS_BACK} />
      <Status error={error} data={data} onRetry={load} />
      {data && (
        <>
          {own.length > 0 && (
            <Card>
              <ul className="divide-y divide-ink/[0.07]">
                {own.map((r) => (
                  <CareItem key={r.id} r={r} o={data} run={run} busy={busy} />
                ))}
              </ul>
            </Card>
          )}
          {shared.length > 0 && (
            <Card title="Shared with you">
              <ul className="divide-y divide-ink/[0.07]">
                {shared.map((r) => (
                  <CareItem key={r.id} r={r} o={data} run={run} busy={busy} />
                ))}
              </ul>
            </Card>
          )}
          <a href="#/pets/routine/new" className="mt-6 block">
            <Button kind={own.length ? 'secondary' : 'primary'}>Add a routine</Button>
          </a>
        </>
      )}
    </Page>
  )
}

function LogScreen({ data, error, run, load }: PetsProps) {
  return (
    <Page>
      <PageHeader title="Log" sub="Tap an entry to remove it" back={PETS_BACK} />
      <Status error={error} data={data} onRetry={load} />
      {data &&
        (data.log.length === 0 ? (
          <p className="mt-6 rounded-2xl neu-inset px-4 py-3 text-sm text-ink-soft">Nothing logged yet. Mark care done from Care, or log a weight from a pet.</p>
        ) : (
          <Sections sections={byMonth(data.log, (e) => e.on)}>
            {(list) => (
              <Card className="mt-0!">
                <Rows>
                  {list.map((e) => (
                    <LogRow key={e.id} e={e} o={data} run={run} />
                  ))}
                </Rows>
              </Card>
            )}
          </Sections>
        ))}
    </Page>
  )
}

/** When a trip's first and last days still count as home (open decision D7, DECISIONS.md 340). */
function PetsSettings({ data, error, busy, run, load }: PetsProps) {
  const [report, setReport] = useState(data?.settings.reportAfter ?? '')
  const [release, setRelease] = useState(data?.settings.releaseBefore ?? '')
  const [saved, setSaved] = useState(false)
  if (data && !report && !release) {
    setReport(data.settings.reportAfter)
    setRelease(data.settings.releaseBefore)
  }
  async function save(e: FormEvent) {
    e.preventDefault()
    setSaved(await run(() => petsApi.settings(report, release)))
  }
  return (
    <Page>
      <PageHeader title="Pets settings" back={PETS_BACK} />
      <Status error={error} data={data} onRetry={load} />
      {data && (
        <Card title="Home days">
          <form onSubmit={(e) => void save(e)} className="p-5 pt-3 text-sm">
            <p className="text-ink-soft">Care is planned on days you’re home. A trip’s first and last days still count as home when there’s time before you leave or after you’re back.</p>
            <Field label="A trip’s first day is home if you report at or after">
              <input type="time" value={report} onChange={(e) => (setReport(e.target.value), setSaved(false))} required className={fieldCls} />
            </Field>
            <Field label="A trip’s last day is home if you’re released by">
              <input type="time" value={release} onChange={(e) => (setRelease(e.target.value), setSaved(false))} required className={fieldCls} />
            </Field>
            <Button type="submit" disabled={busy} className="mt-5">
              {saved ? 'Saved' : 'Save'}
            </Button>
            <button type="button" disabled={busy} onClick={() => void run(() => petsApi.settings('12:00', '18:00')).then(() => (setReport('12:00'), setRelease('18:00')))} className={`${smallBtn} mt-4`}>
              Back to noon and 6 PM
            </button>
          </form>
        </Card>
      )}
    </Page>
  )
}
