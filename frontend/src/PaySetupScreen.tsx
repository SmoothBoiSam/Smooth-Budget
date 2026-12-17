import { useCallback, useEffect, useState, type ChangeEvent, type ReactNode } from 'react'
import { ApiError, paydayApi, questsApi, type IncomeSummary, type PaydaySummary, type PayProfile, type QuestInfo, type StubListItem, type StubReview } from './api'
import { byMonth } from './groups'
import { IncomeCard, PastOtherIncome, UpcomingPaydays } from './Income'
import { QuestRow } from './QuestsGoals'
import { DateField, ErrorNotice, GearLink, Loading, Page, PageHeader, Row, Rows, Sections } from './ui'
import { BUDGET_BACK } from './nav'
import { formatCents, formatDay } from './format'


/**
 * Income (DECISIONS.md 254, 427): a card of what's come in with a chart, the current pay period's quest, and Upcoming
 * Paydays (every payday your schedules cover and the other income you expect, by date, with + Add Expected Other Income).
 * Finished paychecks are pay period quests in Quests → Completed Quests; schedules are in Flights → Schedule. Its gear
 * opens Income settings (DECISIONS.md 396): pay stub upload with a review before saving, past other income, and your pay
 * profile. The withholding model and pay rules work on their own, so they aren't shown.
 */
export default function PaySetupScreen({ onSignedOut }: { onSignedOut: () => void }) {
  const [summary, setSummary] = useState<PaydaySummary | null>(null)
  const [income, setIncome] = useState<IncomeSummary | null>(null)
  const [profile, setProfile] = useState<PayProfile | null>(null)
  const [payPeriod, setPayPeriod] = useState<QuestInfo | null>(null)
  const [stubs, setStubs] = useState<StubListItem[]>([])
  const [notice, setNotice] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [review, setReview] = useState<StubReview | null>(null)
  const [busy, setBusy] = useState(false)
  const [sub, setSub] = useState(subFromHash)
  // Schedules moved to Flights (DECISIONS.md 427): an old link there goes on to them.
  useEffect(() => {
    if (window.location.hash.startsWith('#/income/schedules')) window.location.replace('#/flights/schedule')
  }, [])
  useEffect(() => {
    const onHash = () => {
      setSub(subFromHash())
      window.scrollTo(0, 0)
    }
    window.addEventListener('hashchange', onHash)
    return () => window.removeEventListener('hashchange', onHash)
  }, [])

  const fail = useCallback(
    (e: unknown) => {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(e instanceof Error ? e.message : 'Something went wrong.')
    },
    [onSignedOut],
  )
  const load = useCallback(async () => {
    try {
      const [summary, st, inc, pp] = await Promise.all([
        paydayApi.summary(),
        paydayApi.stubs(),
        paydayApi.income().catch(() => null), // an extra: the page still shows without it
        questsApi.currentPayPeriod().catch(() => undefined),
      ])
      setSummary(summary)
      setIncome(inc)
      setProfile(summary.profile)
      setStubs(st)
      setPayPeriod(pp ?? null)
    } catch (e) {
      fail(e)
    }
  }, [fail])
  useEffect(() => {
    void load()
  }, [load])

  async function act(action: () => Promise<unknown>, message: string) {
    setBusy(true)
    setError(null)
    try {
      await action()
      setNotice(message)
      await load()
    } catch (e) {
      fail(e)
    } finally {
      setBusy(false)
    }
  }

  async function pickStub(e: ChangeEvent<HTMLInputElement>) {
    const file = e.target.files?.[0]
    e.target.value = ''
    if (!file) return
    setError(null)
    try {
      setReview(await paydayApi.reviewStub(file))
    } catch (err) {
      fail(err)
    }
  }

  const header = (back: string, backLabel: string, title: string, action?: ReactNode) => (
    <>
      <PageHeader title={title} back={{ href: back, label: backLabel }} action={action} />
      {notice && (
        <p role="status" className="mt-4 rounded-2xl neu-inset px-4 py-3 text-sm text-good">
          {notice}
        </p>
      )}
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
    </>
  )
  if (sub === 'stubs')
    return (
      <Page>
        {header('#/income/settings', 'Income settings', 'Pay stubs')}
        {stubs.length === 0 ? (
          <p className="mt-4 text-sm text-ink-soft">No pay stubs uploaded yet.</p>
        ) : (
          <Sections
            sections={byMonth([...stubs].sort((a, b) => (a.payDate < b.payDate ? 1 : -1)), (s) => s.payDate)}
            open={2}
            note={(list) => `${list.length} · ${formatCents(list.reduce((n, s) => n + s.netCents, 0))}`}
          >
            {(list) => (
              <ul className="divide-y divide-ink/[0.07] overflow-hidden rounded-2xl neu">
                {list.map((s) => (
                  <li key={s.id} className="flex items-center justify-between gap-3 px-4 py-2.5 text-sm">
                    <span>
                      <span className="font-medium">Paid {formatDay(s.payDate)}</span>
                      <span className="block text-xs text-ink-soft">
                        {formatDay(s.periodStart)}–{formatDay(s.periodEnd)} · gross {formatCents(s.grossCents)}
                      </span>
                    </span>
                    <span className="flex items-center gap-3">
                      <span className="font-semibold tabular-nums">{formatCents(s.netCents)}</span>
                      <button type="button" aria-label={`Remove the stub paid ${formatDay(s.payDate)}`} onClick={() => void act(() => paydayApi.removeStub(s.id), 'Removed.')} className="text-xs text-danger">
                        Remove
                      </button>
                    </span>
                  </li>
                ))}
              </ul>
            )}
          </Sections>
        )}
      </Page>
    )

  const stubsSection = (
    <Section title="Pay stubs" hint="Pay advice PDFs: 2 at least, 6 is better. You check the numbers first; the file isn’t kept.">
      <FileButton label="Upload a pay stub" accept=".pdf,application/pdf" onChange={pickStub} />
      {review && <StubReviewCard r={review} busy={busy} onCancel={() => setReview(null)} onSave={() => void act(async () => {
        const saved = await paydayApi.confirmStub(review.stub)
        setReview(null)
        if (saved.varianceCents !== null) setNotice(`Saved. The app had predicted ${formatCents(saved.predictedNetCents ?? 0)}; it was ${formatCents(saved.actualNetCents)}.`)
      }, 'Saved. Your forecast learned from it.')} />}
      <SubLink href="#/income/stubs" title="View pay stubs" detail={stubs.length === 0 ? 'None uploaded yet' : `${stubs.length} ${stubs.length === 1 ? 'stub' : 'stubs'}, latest paid ${formatDay(stubs.reduce((a, b) => (a.payDate > b.payDate ? a : b)).payDate)}`} />
    </Section>
  )

  // Income settings (DECISIONS.md 396): what the forecast learns from that you rarely change.
  if (sub === 'settings')
    return (
      <Page>
        {header('#/income', 'Income', 'Income settings')}
        {!summary && !error && <Loading />}
        {summary && stubsSection}
        <Section title="Past other income" hint="Other income from the last 12 months, expected or not.">
          <PastOtherIncome onSignedOut={onSignedOut} />
        </Section>
        {profile && <ProfileSection p={profile} busy={busy} act={act} />}
      </Page>
    )

  return (
    <Page>
      {header(BUDGET_BACK.href, BUDGET_BACK.label, 'Income', <GearLink href="#/income/settings" label="Income settings" />)}
      {!summary && !error && <Loading />}
      {income && <IncomeCard s={income} />}

      {payPeriod && (
        <Section title="Current Pay Period">
          <QuestRow q={payPeriod} />
        </Section>
      )}

      {summary && (
        <Section title="Upcoming Paydays">
          <UpcomingPaydays s={summary} onSignedOut={onSignedOut} onChanged={() => void load()} />
        </Section>
      )}
    </Page>
  )
}

/** "View schedules" and "View pay stubs" (DECISIONS.md 184): a row that opens the list on its own page. */
function SubLink({ href, title, detail }: { href: string; title: string; detail: string }) {
  return (
    <div className="neu mt-3 rounded-3xl">
      <Rows>
        <Row label={<span className="font-semibold">{title}</span>} hint={detail} href={href} />
      </Rows>
    </div>
  )
}

const subFromHash = () => {
  const h = window.location.hash
  return h.startsWith('#/income/stubs') ? 'stubs' : h.startsWith('#/income/settings') ? 'settings' : null
}

type Act = (action: () => Promise<unknown>, message: string) => Promise<void>

function Section({ title, hint, children }: { title: string; hint?: string; children: ReactNode }) {
  return (
    <section className="mt-6">
      <h2 className="px-1 text-sm font-semibold text-ink-soft">{title}</h2>
      {hint && <p className="px-1 text-xs text-ink-faint">{hint}</p>}
      <div className="mt-2">{children}</div>
    </section>
  )
}

function FileButton({ label, accept, onChange }: { label: string; accept: string; onChange: (e: ChangeEvent<HTMLInputElement>) => void }) {
  return (
    <label className="block cursor-pointer rounded-2xl neu py-3 text-center text-sm font-medium focus-within:ring-2 focus-within:ring-accent">
      {label}
      <input type="file" accept={accept} onChange={onChange} className="sr-only" />
    </label>
  )
}

function StubReviewCard({ r, busy, onCancel, onSave }: { r: StubReview; busy: boolean; onCancel: () => void; onSave: () => void }) {
  const s = r.stub
  return (
    <div className="mt-3 neu rounded-3xl p-5 ring-2 ring-accent">
      <p className="text-sm font-semibold">
        Paid {formatDay(s.payDate)} for {formatDay(s.periodStart)}–{formatDay(s.periodEnd)}
        {r.replaces ? ' (replaces the stub you saved for this date)' : ''}
      </p>
      <p className="text-xs text-ink-soft">Check these numbers against your stub before saving. Only the numbers are kept.</p>
      <dl className="mt-2 space-y-0.5 text-sm">
        {s.earnings.map((e) => (
          <Line key={'e' + e.name} label={e.name + (e.hours !== null ? ` (${e.hours} h)` : '')} cents={e.currentCents} />
        ))}
        <Line label="Gross" cents={s.grossCents} strong />
        <Line label="Federal taxable" cents={s.fedTaxableCents} muted />
        {s.taxes.map((t) => (
          <Line key={'t' + t.name} label={t.name} cents={-t.currentCents} />
        ))}
        {[...s.preTax, ...s.afterTax].map((d) => (
          <Line key={'d' + d.name} label={d.name} cents={-d.currentCents} />
        ))}
        <Line label="Net pay" cents={s.netCents} strong />
      </dl>
      {(s.userHoursEarned !== null || s.vacationHoursEarned !== null) && (
        <p className="mt-1 text-xs text-ink-soft">
          Earned this period: {s.userHoursEarned ?? 0} user and {s.vacationHoursEarned ?? 0} vacation hours.
        </p>
      )}
      <ul className="mt-2 space-y-0.5 text-xs">
        {r.checks.map((c) => (
          <li key={c} className="text-good">
            ✓ {c}
          </li>
        ))}
        {r.problems.map((p) => (
          <li key={p} className="text-danger">
            ✗ {p}
          </li>
        ))}
      </ul>
      <div className="mt-3 flex gap-3">
        <button type="button" onClick={onCancel} className="flex-1 rounded-2xl neu py-3 text-sm font-semibold text-danger">
          Cancel
        </button>
        <button type="button" disabled={busy || r.problems.length > 0} onClick={onSave} className="flex-1 rounded-2xl bg-primary shadow-neu-sm py-3 text-sm font-semibold text-primary-ink disabled:opacity-40">
          Save stub
        </button>
      </div>
    </div>
  )
}

function Line({ label, cents, strong, muted }: { label: string; cents: number; strong?: boolean; muted?: boolean }) {
  return (
    <div className={`flex justify-between gap-3 ${strong ? 'border-t border-ink/10 pt-0.5 font-semibold' : ''} ${muted ? 'text-ink-soft' : ''}`}>
      <dt>{label}</dt>
      <dd className="tabular-nums">{cents < 0 ? `−${formatCents(-cents)}` : formatCents(cents)}</dd>
    </div>
  )
}

function NumberInput({ label, value, step, onChange }: { label: string; value: number; step: number; onChange: (v: number) => void }) {
  return (
    <input
      aria-label={label}
      type="number"
      step={step}
      value={value}
      onChange={(e) => {
        const v = Number(e.target.value)
        if (e.target.value !== '' && Number.isFinite(v)) onChange(v)
      }}
      className="w-20 rounded-md neu-inset px-1.5 py-0.5 text-right tabular-nums"
    />
  )
}

function ProfileSection({ p, busy, act }: { p: PayProfile; busy: boolean; act: Act }) {
  const [d, setD] = useState(p)
  const changed =
    d.hireDate !== p.hireDate || d.yearsOfService !== p.yearsOfService || d.fullTime !== p.fullTime || d.holidayPay !== p.holidayPay || d.flatNetPercent !== p.flatNetPercent
  const save = () =>
    act(() => paydayApi.setProfile({ hireDate: d.hireDate, yearsOfService: d.yearsOfService, fullTime: d.fullTime, holidayPay: d.holidayPay, flatNetPercent: d.flatNetPercent }), 'Profile saved.')
  return (
    <Section title="Pay profile" hint="Your rate follows your years of service.">
      <div className="space-y-2 rounded-2xl neu p-4 text-sm">
        <div className="flex items-center justify-between gap-2">
          <span aria-hidden>InFlight date of hire</span>
          {/* A drawn box, so it shows even before a date is set (DECISIONS.md 261). */}
          <span className="flex w-44 shrink-0">
            <DateField label="Date of hire" placeholder="Pick a date" value={d.hireDate ?? ''} onChange={(v) => setD({ ...d, hireDate: v || null })} />
          </span>
        </div>
        <p className="text-xs text-ink-soft">
          {p.hireDate
            ? `${p.yearsOfService} completed year${p.yearsOfService === 1 ? '' : 's'}: ${formatCents(p.rateCents)}/hour now.${p.nextRaiseOn && p.nextRaiseRateCents ? ` It goes up to ${formatCents(p.nextRaiseRateCents)} on ${formatDay(p.nextRaiseOn)}, ${p.nextRaiseOn.slice(0, 4)}.` : ''}`
            : `${formatCents(p.rateCents)}/hour now. Add your date of hire and it rises each anniversary.`}
        </p>
        {!d.hireDate && (
          <label className="flex items-center justify-between gap-2">
            Or: completed years of service
            <NumberInput label="Years of service" value={d.yearsOfService} step={1} onChange={(v) => setD({ ...d, yearsOfService: Math.max(0, Math.round(v)) })} />
          </label>
        )}
        <label className="flex items-center gap-2">
          <input type="checkbox" checked={d.fullTime} onChange={() => setD({ ...d, fullTime: !d.fullTime })} className="accent-accent" />
          Full-time (80-hour line guarantee; part-time is 40)
        </label>
        <label className="flex items-center gap-2">
          <input type="checkbox" checked={d.holidayPay} onChange={() => setD({ ...d, holidayPay: !d.holidayPay })} className="accent-accent" />
          Eligible for holiday pay
        </label>
        <label className="flex items-center justify-between gap-2">
          Take-home with fewer than 2 stubs (% of gross)
          <NumberInput label="Flat take-home percent" value={d.flatNetPercent} step={1} onChange={(v) => setD({ ...d, flatNetPercent: Math.round(v) })} />
        </label>
        {changed && (
          <button type="button" disabled={busy} onClick={() => void save()} className="rounded-lg bg-primary shadow-neu-sm px-3 py-1.5 text-xs font-semibold text-primary-ink">
            Save profile
          </button>
        )}
      </div>
    </Section>
  )
}
