import { useCallback, useEffect, useState, type ReactNode } from 'react'
import { ApiError, accountsApi, debtApi, questsApi, type AccountHistory, type Debt, type DebtGroup, type DebtSummary, type InterestHistory, type QuestInfo } from './api'
import { AccountPage, LoanPage } from './AccountsMenu'
import MonthlyContributions from './MonthlyContributions'
import { QuestRow } from './QuestsGoals'
import { useResume } from './offline'
import { ErrorNotice, GearLink, Loading, Page, PageHeader } from './ui'
import { BUDGET_BACK } from './nav'
import { formatCents, formatDay, formatMonth } from './format'

/**
 * Each account's line on a chart, in a fixed order (never cycled): the Income chart's three colors (checked for colorblind
 * separation and contrast, DECISIONS.md 254) and a fourth (345). A fifth account on goes gray; its row names it.
 */
const SERIES = ['var(--color-accent)', 'var(--color-chart-other)', 'var(--color-primary)', 'var(--color-chart-4)']
const seriesColor = (i: number) => SERIES[i] ?? 'var(--color-ink-faint)'

type Point = { date: string; totalCents: number; byAccount: number[] }
type Line = { id: string; name: string; balanceCents: number; hint?: string; open: () => void }
type Months = InterestHistory['months']

/**
 * Accounts (DECISIONS.md 410), in place of Debit, Debt and Savings: a card for each kind you have (Checking, Savings,
 * Credit, Loans) with what's in it or owed now, a year of each account's balance and the total, and a row for each account
 * that opens its edit menu. Savings and debts add a small chart of interest. Savings, Credit and Loans each list their
 * quests (DECISIONS.md 420: savings goals are Savings Quests now) and start a new one. Monthly
 * Contributions (what was Extra money) is last. Adding accounts, banks and files, and closed accounts are behind the gear.
 */
export default function AccountsHome({ onSignedOut }: { onSignedOut: () => void }) {
  const [checking, setChecking] = useState<AccountHistory | null>(null)
  const [savings, setSavings] = useState<AccountHistory | null>(null)
  const [debt, setDebt] = useState<DebtSummary | null>(null)
  const [interest, setInterest] = useState<InterestHistory | null>(null)
  const [quests, setQuests] = useState<QuestInfo[]>([])
  const [error, setError] = useState<string | null>(null)
  const [open, setOpen] = useState<{ kind: 'account' | 'debt'; id: string } | null>(null)
  const [version, setVersion] = useState(0)
  const [busy, setBusy] = useState(false)
  const [notice, setNotice] = useState<string | null>(null)

  const load = useCallback(async () => {
    try {
      const [c, s, d, i, q] = await Promise.all([
        accountsApi.history('checking'),
        accountsApi.history('savings'),
        debtApi.summary(),
        debtApi.interest().catch(() => null),
        questsApi.overview().catch(() => null),
      ])
      if (q) setQuests(q.quests)
      setChecking(c)
      setSavings(s)
      setDebt(d)
      setInterest(i)
      setError(null)
    } catch (e) {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(e instanceof Error ? e.message : 'Your accounts couldn’t load.')
    }
  }, [onSignedOut])
  useEffect(() => {
    void load()
  }, [load])
  useResume(load)

  // An account changed in its edit menu: everything here, Monthly Contributions too, can move.
  function changed() {
    void load()
    setVersion((v) => v + 1)
  }

  async function fromBank() {
    setBusy(true)
    try {
      const r = await debtApi.fromBank()
      setNotice(r.message ?? `Filled in ${r.updated} ${r.updated === 1 ? 'card' : 'cards'} from your bank.`)
      changed()
    } catch (e) {
      setNotice(e instanceof Error ? e.message : 'Your bank couldn’t be asked.')
    } finally {
      setBusy(false)
    }
  }

  const debts = debt?.debts ?? []
  const cards = debts.filter((d) => d.isCard)
  const loans = debts.filter((d) => !d.isCard)
  const openDebt = (d: Debt | undefined, id: string) => setOpen(d?.accountId ? { kind: 'account', id: d.accountId } : { kind: 'debt', id })
  const ready = checking && savings && debt
  const none = ready && checking.series.length === 0 && savings.series.length === 0 && debts.length === 0
  // A card's or loan's quests: the ones going, and one finished that's still the latest for it.
  const debtQuests = (list: Debt[]) => quests.filter((q) => q.kind === 'debt' && list.some((d) => d.id === q.debtId) && (!q.done || !quests.some((o) => o.debtId === q.debtId && !o.done)))
  const isCardCharge = (debtId: string | null) => debtId === null || debts.find((d) => d.id === debtId)?.isCard !== false

  return (
    <Page>
      <PageHeader title="Accounts" back={BUDGET_BACK} action={<GearLink href="#/more/accounts/settings" label="Account settings" />} />
      {error && <ErrorNotice message={error} onRetry={() => void load()} />}
      {!ready && !error && <Loading />}
      {notice && (
        <p role="status" className="mt-4 rounded-2xl neu-inset px-4 py-3 text-sm text-ink-soft">
          {notice}
        </p>
      )}
      {none && <p className="mt-6 px-1 text-sm text-ink-soft">No accounts yet. Connect a bank or add one under the gear.</p>}

      {debt && debt.needsDetailsCount > 0 && (
        <section className="mt-4 rounded-2xl neu-inset p-4 text-gold-ink">
          <p className="text-sm font-semibold">
            {debt.needsDetailsCount === 1 ? '1 card needs' : `${debt.needsDetailsCount} cards need`} an APR and minimum payment
          </p>
          <p className="mt-0.5 text-xs">They’re on your statement. Until then they aren’t in Monthly Contributions.</p>
          <button type="button" disabled={busy} onClick={() => void fromBank()} className="mt-3 rounded-full bg-surface px-3 py-1.5 text-xs font-semibold text-ink disabled:opacity-50">
            {busy ? 'Asking your bank…' : 'Fill in from my bank'}
          </button>
        </section>
      )}

      {ready && checking.series.length > 0 && (
        <BalanceCard
          title="Checking"
          totalCents={checking.totalCents}
          points={checking.points}
          when={formatDay}
          lines={checking.series.map((a) => ({ ...a, open: () => setOpen({ kind: 'account', id: a.id }) }))}
        />
      )}

      {ready && savings.series.length > 0 && (
        <>
          <BalanceCard
            title="Savings"
            totalCents={savings.totalCents}
            points={savings.points}
            when={formatDay}
            lines={savings.series.map((a) => ({ ...a, open: () => setOpen({ kind: 'account', id: a.id }) }))}
          >
            {savings.interest && <MiniBars title="Interest earned" months={savings.interest} tone="good" />}
            <QuestList quests={quests.filter((q) => q.kind === 'savings')} start={{ href: '#/quests/new/savings', label: 'Start a Savings Quest' }} />
          </BalanceCard>
        </>
      )}

      {ready && cards.length > 0 && (
        <DebtCard title="Credit" group={debt.credit} debts={cards} onOpen={openDebt}>
          {interest && <MiniBars title="Interest charged" months={interestFor(interest, isCardCharge)} tone="danger" />}
          <QuestList quests={debtQuests(cards)} start={{ href: '#/quests/new/debt', label: 'Start a Debt Payoff Quest' }} />
        </DebtCard>
      )}

      {ready && loans.length > 0 && (
        <DebtCard title="Loans" group={debt.loans} debts={loans} onOpen={openDebt}>
          {interest && <MiniBars title="Interest charged" months={interestFor(interest, (id) => !isCardCharge(id))} tone="danger" />}
          <QuestList quests={debtQuests(loans)} start={{ href: '#/quests/new/debt', label: 'Start a Debt Payoff Quest' }} />
        </DebtCard>
      )}

      {ready && <MonthlyContributions key={version} onChanged={() => void load()} />}

      {open?.kind === 'account' && <AccountPage id={open.id} onChanged={changed} onClose={() => setOpen(null)} />}
      {open?.kind === 'debt' && <LoanPage id={open.id} onChanged={changed} onClose={() => setOpen(null)} />}
    </Page>
  )
}

/**
 * A card's quests (DECISIONS.md 420): each with its bar and the lines for its milestones, opening its page in Quests,
 * and a button to start another.
 */
function QuestList({ quests, start }: { quests: QuestInfo[]; start: { href: string; label: string } }) {
  return (
    <div className="mt-4 border-t border-ink/10 pt-3">
      {quests.length > 0 && (
        <>
          <h3 className="px-1 text-xs font-semibold text-ink-soft">Quests</h3>
          <ul className="-mx-5 mt-1">
            {quests.map((q) => (
              <li key={q.id}>
                <QuestRow q={q} compact />
              </li>
            ))}
          </ul>
        </>
      )}
      <a href={start.href} className="mt-2 block w-full rounded-2xl neu py-3 text-center text-sm font-medium">
        + {start.label}
      </a>
    </div>
  )
}

/** One group's interest charges, a calendar month at a time, on the same 12 months as all of them. */
function interestFor(h: InterestHistory, keep: (debtId: string | null) => boolean): Months {
  return h.months.map((m) => {
    const [y, mo] = m.month.split('-').map(Number)
    const end = `${mo === 12 ? y + 1 : y}-${String(mo === 12 ? 1 : mo + 1).padStart(2, '0')}-01`
    return { ...m, cents: h.charges.filter((c) => keep(c.debtId) && c.date >= m.month && c.date < end).reduce((t, c) => t + c.amountCents, 0) }
  })
}

/**
 * Credit or Loans: what's owed now, the old Debt card's line (used of the cards' limit, this month's amounts), the last
 * year solid and this month's amounts carried forward dashed until it's paid off, and a row for each card or loan. One
 * left out of the plan has a row and no line.
 */
function DebtCard({ title, group: g, debts, onOpen, children }: { title: string; group: DebtGroup | null; debts: Debt[]; onOpen: (d: Debt | undefined, id: string) => void; children?: ReactNode }) {
  const past = g?.past ?? []
  const points: Point[] = g ? [...g.past, ...g.projection].map((p) => ({ date: p.month, totalCents: p.totalCents, byAccount: p.byAccount })) : []
  const lines: Line[] = (g?.series ?? []).map((sr) => {
    const d = debts.find((x) => x.id === sr.id)
    return { id: sr.id, name: sr.name, balanceCents: d?.balanceCents ?? 0, hint: d?.needsDetails ? 'Add its APR and minimum' : undefined, open: () => onOpen(d, sr.id) }
  })
  const extra: Line[] = debts
    .filter((d) => !lines.some((l) => l.id === d.id))
    .map((d) => ({ id: d.id, name: d.mask ? `${d.name} ••${d.mask}` : d.name, balanceCents: d.balanceCents, hint: d.isHidden ? 'Left out of the plan' : undefined, open: () => onOpen(d, d.id) }))
  const owed = g?.owedCents ?? debts.reduce((t, d) => t + d.balanceCents, 0)
  return (
    <BalanceCard
      title={title}
      totalCents={owed}
      points={points}
      nowIndex={past.length}
      top={g?.limitCents ?? undefined}
      when={formatMonth}
      lines={lines}
      extra={extra}
      sub={
        g && (
          <>
            {(g.limitCents || g.monthlyCents > 0) && (
              <p className="mt-1 text-sm text-ink-soft">
                {g.limitCents ? (
                  <>
                    used of <span className="font-medium tabular-nums">{formatCents(g.limitCents)}</span> ·{' '}
                    <span className="tabular-nums">{Math.round((g.owedCents / g.limitCents) * 100)}%</span>
                    {g.monthlyCents > 0 && ' · '}
                  </>
                ) : null}
                {g.monthlyCents > 0 && (
                  <>
                    <span className="font-medium tabular-nums">{formatCents(g.monthlyCents)}</span> this month
                  </>
                )}
              </p>
            )}
            {g.neverPaysOff && (
              <p role="alert" className="mt-2 text-sm font-medium text-danger">
                At this month’s amounts the interest outruns the payments.
              </p>
            )}
          </>
        )
      }
    >
      {children}
    </BalanceCard>
  )
}

/**
 * A kind's card (DECISIONS.md 410): its name, the total now, a chart of each account's balance (its own color) and the
 * total (the ink line: white in dark mode), and a row for each account with its color's dot, its name and its balance.
 * One account is one line in its color, with no total line (DECISIONS.md 425). Hovering or touching the chart shows that
 * day's numbers in the rows.
 */
function BalanceCard({
  title,
  totalCents,
  sub,
  points,
  nowIndex,
  top,
  when,
  lines,
  extra = [],
  children,
}: {
  title: string
  totalCents: number
  sub?: ReactNode
  points: Point[]
  nowIndex?: number
  top?: number
  when: (iso: string) => string
  lines: Line[]
  extra?: Line[]
  children?: ReactNode
}) {
  const [hover, setHover] = useState<number | null>(null)
  const many = lines.length > 1
  const h = hover === null ? null : points[hover]
  const id = `acct-${title.toLowerCase()}-h`
  const row = (l: Line, dot: ReactNode, value: number) => (
    <li key={l.id}>
      <button type="button" onClick={l.open} className="flex w-full items-center gap-3 py-2.5 text-left">
        {dot}
        <span className="min-w-0 flex-1">
          <span className="block truncate text-sm font-medium">{l.name}</span>
          {l.hint && <span className="block text-xs text-ink-soft">{l.hint}</span>}
        </span>
        <span className="shrink-0 text-sm font-semibold tabular-nums">{formatCents(value)}</span>
      </button>
    </li>
  )
  return (
    <section aria-labelledby={id} className="mt-4 rounded-3xl neu p-5">
      <h2 id={id} className="text-sm font-semibold">
        {title}
      </h2>
      <p className={`text-4xl font-bold tabular-nums tracking-tight ${totalCents < 0 && title === 'Checking' ? 'text-danger' : ''}`}>{formatCents(totalCents)}</p>
      {sub}
      {points.length > 1 && (
        <LinesChart title={title} points={points} nowIndex={nowIndex ?? points.length - 1} top={top} many={many} when={when} hover={hover} onHover={setHover} />
      )}
      <ul className="mt-2 divide-y divide-ink/[0.07]" aria-label={`${title} accounts`}>
        {lines.map((l, k) =>
          row(
            l,
            <span aria-hidden className="size-2.5 shrink-0 rounded-full" style={{ background: seriesColor(k) }} />,
            h ? (h.byAccount[k] ?? 0) : l.balanceCents,
          ),
        )}
        {extra.map((l) => row(l, <span aria-hidden className="size-2.5 shrink-0 rounded-full border border-ink-faint" />, l.balanceCents))}
      </ul>
      {children}
    </section>
  )
}

/**
 * The lines: every account's (thin, its color) and the total (thick ink), solid up to now and dashed after when there's a
 * forecast. One account is just its own line, thick, in its color.
 */
function LinesChart({
  title,
  points,
  nowIndex,
  top,
  many,
  when,
  hover,
  onHover,
}: {
  title: string
  points: Point[]
  nowIndex: number
  top?: number
  many: boolean
  when: (iso: string) => string
  hover: number | null
  onHover: (i: number | null) => void
}) {
  const W = 340
  const H = 150
  const pad = { l: 44, r: 8, t: 10, b: 22 }
  const n = points.length
  const values = points.flatMap((p) => (many ? [p.totalCents, ...p.byAccount] : [p.totalCents]))
  const max = Math.max(...values, 1)
  const min = Math.min(...values, 0)
  // A card group's top is the cards' combined limit (DECISIONS.md 345), unless something's over it.
  const hi = top && top >= max ? top : niceCeil(max)
  const lo = min < 0 ? -niceCeil(-min) : 0
  const x = (i: number) => pad.l + (i / (n - 1)) * (W - pad.l - pad.r)
  const y = (c: number) => pad.t + (1 - (c - lo) / (hi - lo)) * (H - pad.t - pad.b)
  const path = (value: (p: Point) => number, from: number, to: number) =>
    points
      .slice(from, to + 1)
      .map((p, k) => `${k === 0 ? 'M' : 'L'}${x(from + k).toFixed(1)},${y(value(p)).toFixed(1)}`)
      .join('')
  const ahead = nowIndex < n - 1
  const lines = (value: (p: Point) => number) => ({ past: nowIndex > 0 ? path(value, 0, nowIndex) : '', ahead: ahead ? path(value, nowIndex, n - 1) : '' })
  const total = lines((p) => p.totalCents)
  const perAccount = many ? (points[0]?.byAccount ?? []).map((_, k) => lines((p) => p.byAccount[k] ?? 0)) : []
  const grid = [...new Set([lo, 0, hi / 2, hi])].filter((v) => v >= lo && v <= hi)
  const span = (Date.parse(points[n - 1].date) - Date.parse(points[0].date)) / (30.4 * 864e5)
  const tickAt = [0, Math.round((n - 1) / 3), Math.round((2 * (n - 1)) / 3), n - 1]
  const tick = (iso: string) => {
    const d = new Date(iso + 'T00:00:00Z')
    const m = d.toLocaleDateString('en-US', { month: 'short', timeZone: 'UTC' })
    return span > 15 ? `${m} ’${String(d.getUTCFullYear()).slice(2)}` : m
  }
  const h = hover === null ? null : points[hover]

  function onMove(e: React.PointerEvent<SVGSVGElement>) {
    const box = e.currentTarget.getBoundingClientRect()
    const px = ((e.clientX - box.left) / box.width) * W
    const i = Math.round(((px - pad.l) / (W - pad.l - pad.r)) * (n - 1))
    onHover(Math.max(0, Math.min(n - 1, i)))
  }

  return (
    <figure className="mt-3">
      <figcaption className="flex items-baseline justify-between gap-3 text-xs text-ink-soft">
        <span>{ahead ? (nowIndex > 0 ? 'The last year, then at this month’s amounts' : 'At this month’s amounts') : 'The last year'}</span>
        <span className="tabular-nums" aria-live="polite">
          {h ? `${when(h.date)}: ${formatCents(h.totalCents)}` : ''}
        </span>
      </figcaption>
      <svg
        viewBox={`0 0 ${W} ${H}`}
        className="mt-2 w-full touch-none select-none"
        role="img"
        aria-label={`${title}: ${formatCents(points[0].totalCents)} on ${when(points[0].date)}, ${formatCents(points[nowIndex].totalCents)} now${
          ahead ? `, ${formatCents(points[n - 1].totalCents)} by ${when(points[n - 1].date)} at this month’s amounts` : ''
        }.`}
        onPointerMove={onMove}
        onPointerDown={onMove}
        onPointerLeave={() => onHover(null)}
      >
        {grid.map((v) => (
          <g key={v}>
            <line x1={pad.l} x2={W - pad.r} y1={y(v)} y2={y(v)} className={v === 0 && lo < 0 ? 'stroke-slate-300' : 'stroke-slate-200'} strokeWidth={1} />
            <text x={pad.l - 6} y={y(v) + 3} textAnchor="end" className="fill-slate-500 text-[10px] tabular-nums">
              {shortMoney(v)}
            </text>
          </g>
        ))}
        {perAccount.map((l, k) => (
          <g key={k} style={{ stroke: seriesColor(k) }} fill="none" strokeWidth={1.5} strokeLinejoin="round" strokeLinecap="round">
            {l.past && <path d={l.past} />}
            {l.ahead && <path d={l.ahead} strokeDasharray="4 3" />}
          </g>
        ))}
        <g className={many ? 'stroke-ink' : undefined} style={many ? undefined : { stroke: seriesColor(0) }} fill="none" strokeWidth={2.5} strokeLinejoin="round" strokeLinecap="round">
          {total.past && <path d={total.past} />}
          {total.ahead && <path d={total.ahead} strokeDasharray="6 4" />}
        </g>
        {ahead && nowIndex > 0 && (
          <g>
            <line x1={x(nowIndex)} x2={x(nowIndex)} y1={pad.t} y2={H - pad.b} className="stroke-slate-300" strokeWidth={1} />
            <text x={x(nowIndex) + 3} y={pad.t + 8} className="fill-slate-500 text-[10px]">
              Now
            </text>
          </g>
        )}
        {tickAt.map((i, k) => (
          <text key={k} x={x(i)} y={H - 6} textAnchor={k === 0 ? 'start' : k === tickAt.length - 1 ? 'end' : 'middle'} className="fill-slate-500 text-[10px]">
            {tick(points[i].date)}
          </text>
        ))}
        {h && hover !== null && (
          <g>
            <line x1={x(hover)} x2={x(hover)} y1={pad.t} y2={H - pad.b} className="stroke-slate-400" strokeWidth={1} strokeDasharray="3 3" />
            {many &&
              h.byAccount.map((v, k) => <circle key={k} cx={x(hover)} cy={y(v)} r={3.5} style={{ fill: seriesColor(k) }} className="stroke-surface" strokeWidth={2} />)}
            <circle cx={x(hover)} cy={y(h.totalCents)} r={4} className={`stroke-surface ${many ? 'fill-ink' : ''}`} style={many ? undefined : { fill: seriesColor(0) }} strokeWidth={2} />
          </g>
        )}
      </svg>
    </figure>
  )
}

/** A small chart of interest, a bar a calendar month for the last 12 (this one lighter, still going); tap a bar for its amount. */
function MiniBars({ title, months, tone }: { title: string; months: Months; tone: 'good' | 'danger' }) {
  const [picked, setPicked] = useState<number | null>(null)
  const total = months.reduce((t, m) => t + m.cents, 0)
  if (total === 0) return <p className="mt-3 border-t border-ink/[0.07] pt-3 text-xs text-ink-soft">{title}: none in the last 12 months.</p>
  const top = Math.max(...months.map((m) => m.cents), 1) * 1.1
  const shown = picked ?? months.length - 1
  const m = months[shown]
  const label = (iso: string) => new Date(iso + 'T00:00:00Z').toLocaleDateString('en-US', { month: 'long', timeZone: 'UTC' })
  const bar = tone === 'good' ? 'bg-good/80' : 'bg-danger/80'
  const ring = tone === 'good' ? 'ring-good' : 'ring-danger'
  return (
    <div className="mt-3 border-t border-ink/[0.07] pt-3">
      <div className="flex items-baseline justify-between gap-3 text-xs">
        <span className="font-semibold">{title}</span>
        <span aria-live="polite" className="text-ink-soft tabular-nums">
          {label(m.month)}
          {m.current ? ' so far' : ''}: <span className="font-semibold text-ink">{formatCents(m.cents)}</span>
        </span>
      </div>
      <p className="text-[11px] text-ink-soft tabular-nums">{formatCents(total)} in the last 12 months</p>
      <div aria-hidden className="mt-2 flex h-12 items-end gap-1 border-b border-ink/15">
        {months.map((x, i) => (
          <button key={x.month} type="button" tabIndex={-1} onClick={() => setPicked(i)} className="flex h-full flex-1 items-end justify-center">
            <span
              className={`block w-full max-w-5 rounded-t ${bar} ${x.current ? 'opacity-45' : ''} ${i === shown ? `ring-2 ${ring} ring-offset-1 ring-offset-surface` : ''}`}
              style={{ height: `${(Math.max(0, x.cents) / top) * 100}%`, minHeight: x.cents > 0 ? 2 : 0 }}
            />
          </button>
        ))}
      </div>
      <ul className="sr-only">
        {months.map((x) => (
          <li key={x.month}>
            {label(x.month)}
            {x.current ? ' so far' : ''}: {formatCents(x.cents)}
          </li>
        ))}
      </ul>
    </div>
  )
}

/** A round axis top at or above the max: 1, 1.5, 2, 2.5, 3, 4, 5, 6 or 8 × a power of ten. */
function niceCeil(cents: number) {
  const dollars = Math.max(1, cents / 100)
  const pow = 10 ** Math.floor(Math.log10(dollars))
  return ([1, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10].map((m) => m * pow).find((v) => v >= dollars) ?? 10 * pow) * 100
}

function shortMoney(cents: number) {
  const d = Math.abs(cents) / 100
  const s = d >= 1000 ? `$${(d / 1000).toFixed(d % 1000 === 0 ? 0 : 1)}k` : `$${Math.round(d)}`
  return cents < 0 ? `−${s}` : s
}
