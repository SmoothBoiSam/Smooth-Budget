import { useState, type FormEvent } from 'react'
import { petsApi, type CareRoutineInfo, type CareTemplate, type PetsOverview, type RepeatKind, type RoutineInput } from './api'
import { ask } from './confirm'
import { icons } from './icons'
import { aroundTrips, canCare, day, fieldCls, go, labelCls, petNames, speciesIcon, type PetsProps } from './pets'
import { Chips, Field, LogRow } from './PetsParts'
import { Button, Card, DateField, ErrorNotice, Loading, Page, PageHeader, Row, Rows, smallBtn, smallBtnOn } from './ui'

const CARE_BACK = { href: '#/pets/care', label: 'Care' }
const WEEKDAYS = ['Sun', 'Mon', 'Tue', 'Wed', 'Thu', 'Fri', 'Sat']
const MONTHS = ['January', 'February', 'March', 'April', 'May', 'June', 'July', 'August', 'September', 'October', 'November', 'December']

const repeatOptions: { value: RepeatKind; label: string }[] = [
  { value: 'EveryDays', label: 'Every few days' },
  { value: 'AfterDone', label: 'Days after it’s done' },
  { value: 'Weekly', label: 'Weekly' },
  { value: 'Monthly', label: 'Monthly' },
  { value: 'Yearly', label: 'Yearly' },
]

/** "Every 14 days", "7 days after it's done", "Mon and Thu", "Monthly on the 1st", "Yearly on Mar 3". */
function scheduleText(r: Pick<CareRoutineInfo, 'repeat' | 'every' | 'weekdays' | 'day' | 'month'>) {
  const dayOf = r.day === -1 ? 'the last day' : `the ${ordinal(r.day)}`
  switch (r.repeat) {
    case 'EveryDays':
      return r.every === 1 ? 'Every day' : `Every ${r.every} days`
    case 'AfterDone':
      return `${r.every} ${r.every === 1 ? 'day' : 'days'} after it’s done`
    case 'Weekly':
      return r.weekdays.map((d) => WEEKDAYS[d]).join(', ')
    case 'Monthly':
      return `Monthly on ${dayOf}`
    case 'Yearly':
      return `Yearly on ${MONTHS[r.month - 1].slice(0, 3)} ${r.day === -1 ? 'the last day' : r.day}`
  }
}
const ordinal = (n: number) => `${n}${n % 100 >= 11 && n % 100 <= 13 ? 'th' : ['th', 'st', 'nd', 'rd'][n % 10] ?? 'th'}`

function fromTemplate(t: CareTemplate, o: PetsOverview): RoutineInput {
  // Pets of the kind the template is for (litter for the cats, feeding for the snake); otherwise every pet.
  const fits = o.pets.filter((p) => t.for === 'any' || p.species === t.for)
  const petIds = (t.key === 'feed' ? fits.slice(0, 1) : fits.length ? fits : o.pets).map((p) => p.id)
  return {
    name: t.key === 'custom' ? '' : t.name,
    template: t.key,
    repeat: t.repeat,
    every: t.every,
    anchor: t.repeat === 'EveryDays' ? o.today : null,
    weekdays: [],
    // A yearly one (the vet) starts on today's date; you can change it.
    day: t.repeat === 'Yearly' ? Number(o.today.slice(8)) : t.day,
    month: t.repeat === 'Yearly' ? Number(o.today.slice(5, 7)) : t.month,
    flexEarly: t.flexEarly,
    flexLate: t.flexLate,
    petIds,
    lastDone: null,
  }
}

/** A routine (#/pets/routine/<id>): when it's next planned and why, logging it, its history, and its schedule. "new" starts one from a template. */
export function RoutineScreen({ id, data, error, busy, run, load }: PetsProps & { id: string }) {
  const routine = data?.routines.find((r) => r.id === id)
  if (error && !data)
    return (
      <Page>
        <PageHeader title="Routine" back={CARE_BACK} />
        <div className="mt-6">
          <ErrorNotice message={error} onRetry={load} />
        </div>
      </Page>
    )
  if (!data) return <Loading shape="list" />
  if (id === 'new') return <NewRoutine o={data} error={error} busy={busy} run={run} />
  if (!routine)
    return (
      <Page>
        <PageHeader title="Routine" back={CARE_BACK} />
        <p className="mt-6 rounded-2xl neu-inset px-4 py-3 text-sm text-ink-soft">That routine isn’t on your list anymore.</p>
      </Page>
    )
  return <Routine r={routine} o={data} error={error} busy={busy} run={run} />
}

function NewRoutine({ o, error, busy, run }: { o: PetsOverview; error: string | null; busy: boolean; run: PetsProps['run'] }) {
  const [form, setForm] = useState<RoutineInput | null>(null)
  // Templates for the kinds of pets you have come first.
  const kinds = new Set(o.pets.map((p) => p.species as string))
  const templates = [...o.templates].sort((a, b) => Number(!kinds.has(a.for)) - Number(!kinds.has(b.for)))
  return (
    <Page>
      <PageHeader title="Add a routine" back={CARE_BACK} />
      {error && (
        <div className="mt-6">
          <ErrorNotice message={error} />
        </div>
      )}
      {!form ? (
        <Card title="Start from">
          <Rows>
            {templates.map((t) => (
              <Row
                key={t.key}
                icon={t.for === 'cat' ? icons.cat : t.for === 'snake' ? icons.snake : icons.care}
                label={<span className="font-semibold">{t.name}</span>}
                hint={t.key === 'custom' ? 'Your own schedule' : [t.repeat === 'Yearly' ? 'Yearly' : scheduleText({ ...t, weekdays: [] }), flexText(t.flexEarly, t.flexLate)].join(' · ')}
                onClick={() => setForm(fromTemplate(t, o))}
              />
            ))}
          </Rows>
        </Card>
      ) : (
        <RoutineForm
          o={o}
          initial={form}
          isNew
          busy={busy}
          onSave={async (input) => {
            if (await run(() => petsApi.addRoutine(input))) go('#/pets/care')
          }}
        />
      )}
    </Page>
  )
}

const flexText = (early: number, late: number) =>
  early === 0 && late === 0 ? 'On the day' : early === late ? `${early} ${early === 1 ? 'day' : 'days'} either way` : `${early} early, ${late} late`

function Routine({ r, o, error, busy, run }: { r: CareRoutineInfo; o: PetsOverview; error: string | null; busy: boolean; run: PetsProps['run'] }) {
  const isFeed = r.template === 'feed'
  const lastPrey = o.log.find((l) => l.routineId === r.id && l.prey)?.prey ?? ''
  const [on, setOn] = useState(o.today)
  const [prey, setPrey] = useState(lastPrey)
  const [editing, setEditing] = useState(false)
  const firstPet = o.pets.find((p) => p.id === r.petIds[0])
  const note = aroundTrips(r.next, false, !!r.owner)
  const history = o.log.filter((l) => l.routineId === r.id)

  const log = (outcome: 'done' | 'refused' | 'skipped') =>
    void run(() => petsApi.log({ routineId: r.id, kind: 'care', on, outcome, prey: isFeed ? prey.trim() || null : null }))

  async function remove() {
    if (await ask(`Delete “${r.name}” and its history?`, { yes: 'Delete', danger: true })) {
      if (await run(() => petsApi.deleteRoutine(r.id))) go('#/pets/care')
    }
  }

  return (
    <Page>
      <PageHeader title={r.name} sub={(r.owner ? `${r.owner.name}’s ` : '') + (petNames(o, r.petIds) || 'For the household')} back={CARE_BACK} />
      {error && (
        <div className="mt-6">
          <ErrorNotice message={error} />
        </div>
      )}

      <Card title="Next">
        <div className="flex items-center gap-3 px-5 pb-5 pt-2 text-sm">
          <span className="w-7 shrink-0">{firstPet ? speciesIcon(firstPet.species) : icons.care}</span>
          <span className="min-w-0 flex-1">
            <span className="block text-base font-semibold">{r.next.planned ? day(r.next.planned) : 'No home day nearby'}</span>
            <span className={`block text-xs font-semibold ${r.next.daysUntil < 0 ? 'text-danger' : r.next.daysUntil === 0 ? 'text-gold-ink' : 'text-ink-soft'}`}>
              {r.next.label}
              {r.next.retry ? ' · trying again after a refusal' : ''}
            </span>
            {note && <span className="mt-0.5 block text-xs text-ink-soft">{note}</span>}
          </span>
        </div>
      </Card>

      {canCare(r) && (
        <Card title="Log it">
          <div className="p-5 pt-3 text-sm">
            <div className="flex gap-3">
              <div className="min-w-0 flex-1">
                <span className={labelCls}>On</span>
                <div className="mt-1 flex">
                  <DateField label="Date" placeholder="Today" value={on} max={o.today} onChange={(v) => setOn(v || o.today)} />
                </div>
              </div>
              {isFeed && (
                <label className="min-w-0 flex-1">
                  <span className={labelCls}>Offered</span>
                  <input value={prey} onChange={(e) => setPrey(e.target.value)} maxLength={60} placeholder="small rat" className={fieldCls} />
                </label>
            )}
          </div>
          <div className="mt-4 grid grid-cols-3 gap-2">
            <button type="button" disabled={busy} onClick={() => log('done')} className={`${smallBtnOn} py-2.5`}>
              {isFeed ? 'Ate' : 'Done'}
            </button>
            {isFeed ? (
              <button type="button" disabled={busy} onClick={() => log('refused')} className={`${smallBtn} py-2.5`}>
                Refused
              </button>
            ) : (
              <span />
            )}
            <button type="button" disabled={busy} onClick={() => log('skipped')} className={`${smallBtn} py-2.5`}>
              Skipped
            </button>
          </div>
          {isFeed && <p className="mt-3 text-xs text-ink-soft">A refusal doesn’t restart the count: the next try is planned a few days on.</p>}
        </div>
      </Card>
      )}

      {history.length > 0 && (
        <Card title="History">
          <Rows>
            {history.slice(0, 12).map((e) => (
              <LogRow key={e.id} e={e} o={o} run={run} showPet={r.petIds.length > 1} />
            ))}
          </Rows>
        </Card>
      )}

      <Card title="Schedule">
        {editing ? (
          <RoutineForm
            o={o}
            initial={{ name: r.name, template: r.template, repeat: r.repeat, every: r.every, anchor: r.anchor, weekdays: r.weekdays, day: r.day, month: r.month, flexEarly: r.flexEarly, flexLate: r.flexLate, petIds: r.petIds }}
            busy={busy}
            onSave={async (input) => {
              if (await run(() => petsApi.updateRoutine(r.id, input))) setEditing(false)
            }}
            onCancel={() => setEditing(false)}
          />
        ) : (
          <div className="p-5 pt-3 text-sm">
            {r.fromGuide && (
              <p className="mb-3 rounded-xl bg-ink/[0.05] px-3 py-2 text-xs">
                {r.fromGuide} This schedule is used when the guide has no row for {petNames(o, r.petIds)}.
              </p>
            )}
            <p>{scheduleText(r)}</p>
            <p className="mt-0.5 text-ink-soft">
              {flexText(r.flexEarly, r.flexLate)}
              {r.lastDone ? ` · last done ${day(r.lastDone)}` : ''}
            </p>
            {!r.owner && (
              <div className="mt-4 flex flex-wrap gap-2">
                <button type="button" onClick={() => setEditing(true)} className={smallBtn}>
                  Edit
                </button>
                <button type="button" disabled={busy} onClick={() => void remove()} className={`${smallBtn} text-danger`}>
                  Delete
                </button>
              </div>
            )}
          </div>
        )}
      </Card>
    </Page>
  )
}

function Num({ label, value, onChange, min, max }: { label: string; value: number; onChange: (n: number) => void; min: number; max: number }) {
  return (
    <label className="min-w-0 flex-1">
      <span className={labelCls}>{label}</span>
      <input
        type="number"
        inputMode="numeric"
        min={min}
        max={max}
        value={Number.isNaN(value) ? '' : value}
        onChange={(e) => onChange(e.target.value === '' ? NaN : Math.round(Number(e.target.value)))}
        required
        className={fieldCls}
      />
    </label>
  )
}

function RoutineForm({
  o,
  initial,
  isNew = false,
  busy,
  onSave,
  onCancel,
}: {
  o: PetsOverview
  initial: RoutineInput
  isNew?: boolean
  busy: boolean
  onSave: (r: RoutineInput) => Promise<void>
  onCancel?: () => void
}) {
  const [f, setF] = useState<RoutineInput>({ ...initial, lastDone: initial.lastDone ?? null })
  const set = (patch: Partial<RoutineInput>) => setF((x) => ({ ...x, ...patch }))
  const togglePet = (id: string) => set({ petIds: f.petIds.includes(id) ? f.petIds.filter((p) => p !== id) : [...f.petIds, id] })
  const toggleDay = (d: number) => set({ weekdays: f.weekdays.includes(d) ? f.weekdays.filter((x) => x !== d) : [...f.weekdays, d].sort() })

  function save(e: FormEvent) {
    e.preventDefault()
    void onSave({ ...f, anchor: f.repeat === 'EveryDays' ? f.anchor || o.today : null, lastDone: isNew ? f.lastDone || null : undefined })
  }

  return (
    <form onSubmit={save} className="p-5 pt-3 text-sm">
      <Field label="Name">
        <input value={f.name} onChange={(e) => set({ name: e.target.value })} maxLength={60} required placeholder="Brush teeth" className={fieldCls} />
      </Field>

      {o.pets.length > 0 && (
        <div className="mt-4">
          <span className={labelCls}>For</span>
          <div className="mt-1.5 flex flex-wrap gap-2">
            {o.pets.map((p) => (
              <button key={p.id} type="button" aria-pressed={f.petIds.includes(p.id)} onClick={() => togglePet(p.id)} className={f.petIds.includes(p.id) ? smallBtnOn : smallBtn}>
                {p.name}
              </button>
            ))}
          </div>
          {f.petIds.length === 0 && <p className="mt-1.5 text-xs text-ink-soft">No pet picked: it’s for the household.</p>}
        </div>
      )}

      <div className="mt-4">
        <span className={labelCls}>Repeats</span>
        <Chips label="Repeats" value={f.repeat} onChange={(repeat) => set({ repeat, weekdays: repeat === 'Weekly' && f.weekdays.length === 0 ? [1] : f.weekdays })} options={repeatOptions} />
      </div>

      {(f.repeat === 'EveryDays' || f.repeat === 'AfterDone') && (
        <div className="mt-4 flex gap-3">
          <Num label={f.repeat === 'AfterDone' ? 'Days after it’s done' : 'Every how many days'} value={f.every} onChange={(every) => set({ every })} min={1} max={365} />
          {f.repeat === 'EveryDays' && (
            <div className="min-w-0 flex-1">
              <span className={labelCls}>Counting from</span>
              <div className="mt-1 flex">
                <DateField label="Counting from" placeholder="Today" value={f.anchor ?? ''} onChange={(v) => set({ anchor: v || null })} />
              </div>
            </div>
          )}
        </div>
      )}
      {f.repeat === 'Weekly' && (
        <div role="group" aria-label="Days of the week" className="mt-4 flex flex-wrap gap-2">
          {WEEKDAYS.map((w, d) => (
            <button key={w} type="button" aria-pressed={f.weekdays.includes(d)} onClick={() => toggleDay(d)} className={f.weekdays.includes(d) ? smallBtnOn : smallBtn}>
              {w}
            </button>
          ))}
        </div>
      )}
      {(f.repeat === 'Monthly' || f.repeat === 'Yearly') && (
        <div className="mt-4 flex gap-3">
          {f.repeat === 'Yearly' && (
            <label className="min-w-0 flex-1">
              <span className={labelCls}>Month</span>
              <select value={f.month} onChange={(e) => set({ month: Number(e.target.value) })} className={fieldCls}>
                {MONTHS.map((m, i) => (
                  <option key={m} value={i + 1}>
                    {m}
                  </option>
                ))}
              </select>
            </label>
          )}
          <label className="min-w-0 flex-1">
            <span className={labelCls}>Day</span>
            <select value={f.day} onChange={(e) => set({ day: Number(e.target.value) })} className={fieldCls}>
              {Array.from({ length: 31 }, (_, i) => i + 1).map((d) => (
                <option key={d} value={d}>
                  {d}
                </option>
              ))}
              <option value={-1}>Last day</option>
            </select>
          </label>
        </div>
      )}

      <div className="mt-4 flex gap-3">
        <Num label="Days early is fine" value={f.flexEarly} onChange={(flexEarly) => set({ flexEarly })} min={0} max={30} />
        <Num label="Days late is fine" value={f.flexLate} onChange={(flexLate) => set({ flexLate })} min={0} max={30} />
      </div>
      <p className="mt-1.5 text-xs text-ink-soft">The leeway lets it move to a day you’re home instead of during a trip.</p>

      {isNew && (
        <div className="mt-4">
          <span className={labelCls}>Last done (optional)</span>
          <div className="mt-1 flex">
            <DateField label="Last done" placeholder="Not yet" value={f.lastDone ?? ''} max={o.today} onChange={(v) => set({ lastDone: v || null })} />
          </div>
        </div>
      )}

      <Button type="submit" disabled={busy || !f.name.trim()} className="mt-5">
        {isNew ? 'Add routine' : 'Save'}
      </Button>
      {onCancel && (
        <button type="button" onClick={onCancel} className={`${smallBtn} mt-4`}>
          Cancel
        </button>
      )}
    </form>
  )
}
