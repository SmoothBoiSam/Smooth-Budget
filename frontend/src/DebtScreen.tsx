import { useCallback, useEffect, useState } from 'react'
import { ApiError, debtApi, type Debt, type DebtGroup, type DebtSummary } from './api'
import { useResume } from './offline'
import { InterestCard } from './DebtInterest'
import { MonthlyAmount } from './MonthlyAmount'
import { CardLink, ErrorNotice, Loading, Page, PageHeader, smallBtn } from './ui'
import { BUDGET_BACK } from './nav'
import { formatCents, formatDay, formatMonth } from './format'

const formatApr = (bps: number) => `${(bps / 100).toFixed(2).replace(/\.?0+$/, '')}%`
const plural = (n: number, word: string) => `${n} ${word}${n === 1 ? '' : 's'}`

/**
 * Each card's or loan's line on a chart, in a fixed order (never cycled): the Income chart's three colors (checked for
 * colorblind separation and contrast, DECISIONS.md 254) and a fourth. A fifth card on goes gray; the legend names it.
 */
const SERIES = ['var(--color-accent)', 'var(--color-chart-other)', 'var(--color-primary)', 'var(--color-chart-4)']
const seriesColor = (i: number) => SERIES[i] ?? 'var(--color-ink-faint)'

/**
 * The Debt page (DECISIONS.md 345): Credit (your cards: what's used of their combined limit, each card's line and the
 * total, the last year solid and this month's amounts carried forward dashed), Loans the same way when you have any, and
 * each card and loan with its monthly amount. How the money left over is shared is Extra money in Budget settings. The
 * server does the math.
 */
export default function DebtScreen({ onSignedOut }: { onSignedOut: () => void }) {
  const [saved, setSaved] = useState<DebtSummary | null>(null)
  const [notice, setNotice] = useState<string | null>(null)
  const [error, setError] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)

  const fail = useCallback(
    (e: unknown) => {
      if (e instanceof ApiError && e.status === 401) return onSignedOut()
      setError(e instanceof Error ? e.message : 'Something went wrong.')
    },
    [onSignedOut],
  )

  const load = useCallback(async () => {
    try {
      setSaved(await debtApi.summary())
      setError(null)
    } catch (e) {
      fail(e)
    }
  }, [fail])

  useEffect(() => {
    void load()
  }, [load])
  useResume(load)

  if (!saved) {
    return (
      <Page>
        <PageHeader title="Debt" back={BUDGET_BACK} />
        {error ? <ErrorNotice message={error} onRetry={() => void load()} /> : <Loading />}
      </Page>
    )
  }

  const s = saved
  const visible = s.debts.filter((d) => !d.isHidden)
  const hidden = s.debts.filter((d) => d.isHidden)
  const cards = visible.filter((d) => d.isCard)
  const loans = visible.filter((d) => !d.isCard)

  async function saveAmount(d: Debt, typed: number | null) {
    await debtApi.setAmount(d.id, typed)
    const fixedName = d.isCard ? 'minimum' : 'payment'
    setNotice(typed !== null ? `${d.name}: its ${fixedName} plus ${formatCents(typed)} extra each month.` : `${d.name} is on Auto.`)
    await load()
  }

  const list = (items: Debt[]) => (
    <ul className="mt-2 divide-y divide-ink/[0.07]">
      {items.map((d) => (
        <li key={d.id}>
          <DebtRow d={d} />
          {!d.needsDetails && (d.balanceCents > 0 || d.monthlyCents !== null) && (
            <MonthlyAmount
              key={String(d.monthlyCents)}
              name={d.name}
              typedCents={d.monthlyCents}
              plannedCents={d.plannedCents}
              extraCents={d.extraCents}
              why={d.amountWhy}
              note={d.amountNote}
              fixed={{ label: d.isCard ? 'Minimum' : 'Payment', cents: Math.min(d.minimumCents ?? 0, Math.max(0, d.balanceCents)) }}
              onSave={(typed) => saveAmount(d, typed)}
            />
          )}
        </li>
      ))}
    </ul>
  )

  return (
    <Page>
      <PageHeader title="Debt" back={BUDGET_BACK} />

      {notice && (
        <p role="status" className="mt-4 rounded-2xl neu-inset px-4 py-3 text-sm text-good">
          {notice}
        </p>
      )}
      {error && <Alert text={error} />}
      {/* This month's card payments, held to what the pay tasks are sending (DECISIONS.md 362). */}
      {s.heldNote && <p className="mt-4 rounded-2xl neu-inset px-4 py-3 text-sm text-ink-soft">{s.heldNote}</p>}

      <GroupCard title="Credit" group={s.credit} empty="No cards yet. Credit cards show up here once they’re connected or imported." />
      {s.loans && <GroupCard title="Loans" group={s.loans} />}

      {s.needsDetailsCount > 0 && (
        <NeedsDetails
          count={s.needsDetailsCount}
          busy={busy}
          onFromBank={async () => {
            setBusy(true)
            try {
              const r = await debtApi.fromBank()
              setNotice(r.message ?? `Filled in ${plural(r.updated, 'card')} from your bank. Check them below.`)
              await load()
            } catch (e) {
              fail(e)
            } finally {
              setBusy(false)
            }
          }}
        />
      )}

      <InterestCard />

      <section aria-labelledby="debts-h" className="mt-4 rounded-3xl neu p-5">
        <h2 id="debts-h" className="text-sm font-semibold">
          Accounts
        </h2>
        <p className="mt-0.5 text-xs text-ink-soft">
          Each one’s amount is planned in your budget. Money left over is shared by{' '}
          <a href="#/budget/plan" className="font-medium text-accent">
            Extra money ›
          </a>
        </p>
        {visible.length === 0 ? (
          <p className="mt-2 text-xs text-ink-soft">No debts yet. Credit cards show up here once they’re connected or imported.</p>
        ) : (
          <>
            {list(cards)}
            {loans.length > 0 && (
              <>
                <h3 className="mt-4 text-xs font-semibold text-ink-soft">Loans</h3>
                {list(loans)}
              </>
            )}
          </>
        )}
        {hidden.length > 0 && (
          <p className="mt-3 text-xs text-ink-soft">
            Hidden from the plan:{' '}
            {hidden.map((d, i) => (
              <span key={d.id}>
                {i > 0 && ', '}
                <a href={pageOf(d)} className={`${smallBtn} py-1! text-accent`}>
                  {d.name}
                </a>
              </span>
            ))}
          </p>
        )}
        {/* Cards and loans are added and edited in More → Accounts (DECISIONS.md 326). */}
        <CardLink href="#/more/accounts">Add or change cards and loans</CardLink>
      </section>
    </Page>
  )
}

function Alert({ text }: { text: string }) {
  return (
    <p role="alert" className="mt-4 rounded-2xl neu-inset px-4 py-3 text-sm text-danger">
      {text}
    </p>
  )
}

function NeedsDetails({ count, busy, onFromBank }: { count: number; busy: boolean; onFromBank: () => void }) {
  return (
    <section className="mt-4 rounded-2xl neu-inset p-4 text-gold-ink">
      <p className="text-sm font-semibold">
        {count === 1 ? '1 card needs' : `${count} cards need`} an APR and minimum payment
      </p>
      <p className="mt-0.5 text-xs">They’re on your statement. Until then they aren’t in the plan below.</p>
      <button type="button" disabled={busy} onClick={onFromBank} className="mt-3 rounded-full bg-surface px-3 py-1.5 text-xs font-semibold text-ink disabled:opacity-50">
        {busy ? 'Asking your bank…' : 'Fill in from my bank'}
      </button>
    </section>
  )
}

/** A card's account page, or a loan's, in More → Accounts; back comes here (DECISIONS.md 326). */
const pageOf = (d: Debt) => (d.accountId ? `#/more/accounts/${d.accountId}?back=debt` : `#/more/accounts/loan/${d.id}?back=debt`)

function DebtRow({ d }: { d: Debt }) {
  return (
    <a href={pageOf(d)} className="block w-full py-2.5 text-left">
      <div className="flex items-baseline justify-between gap-3">
        <span className="truncate text-sm font-medium">
          {d.name}
          {d.mask && <span className="text-ink-faint"> ••{d.mask}</span>}
        </span>
        <span className="shrink-0 text-sm font-semibold tabular-nums">{formatCents(d.balanceCents)}</span>
      </div>
      {d.needsDetails ? (
        <p className="mt-0.5 text-xs font-medium text-gold-ink">Add the APR and minimum ›</p>
      ) : d.balanceCents === 0 ? (
        <p className="mt-0.5 text-xs text-good">Paid off</p>
      ) : (
        <p className="mt-0.5 text-xs text-ink-soft">
          {d.aprBps !== null && `${formatApr(d.aprBps)} APR`}
          {d.minimumCents !== null && ` · ${formatCents(d.minimumCents)} ${d.isCard ? 'min' : 'payment'}`}
          {d.nextDueDate && ` · due ${formatDay(d.nextDueDate)}${d.dueDay === 31 ? ' (last day)' : ''}`}
          {d.paidOffBy && <span className="text-ink-soft"> · paid off {formatMonth(d.paidOffBy)}</span>}
        </p>
      )}
      {d.utilizationPercent !== null && d.isCard && (
        <div className="mt-2 flex items-center gap-2">
          <div className="h-1.5 flex-1 overflow-hidden rounded-full neu-inset" aria-hidden>
            <div
              className={`h-full rounded-full ${d.utilizationPercent > 30 ? 'bg-gold' : 'bg-good'}`}
              style={{ width: `${Math.min(100, d.utilizationPercent)}%` }}
            />
          </div>
          <span className="shrink-0 text-[11px] tabular-nums text-ink-soft">{d.utilizationPercent}% of limit used</span>
        </div>
      )}
      {/* Interest charges you filed (or the app found) on this card or loan (DECISIONS.md 232). */}
      {d.lastInterestCents !== null && d.lastInterestDate && (
        <p className="mt-1.5 text-xs text-ink-soft tabular-nums">
          Interest: {formatCents(d.lastInterestCents)} on {formatDay(d.lastInterestDate)} · {formatCents(d.interestChargedThisYearCents)} this year
        </p>
      )}
    </a>
  )
}

/** Credit or Loans: what's owed, this month's amounts, and the chart. */
function GroupCard({ title, group: g, empty }: { title: string; group: DebtGroup | null; empty?: string }) {
  const points = g ? [...g.past, ...g.projection] : []
  return (
    <section aria-label={title} className="mt-4 rounded-3xl neu p-5">
      <p className="text-sm font-semibold">{title}</p>
      <p className="text-4xl font-bold tabular-nums tracking-tight">{formatCents(g?.owedCents ?? 0)}</p>
      {g ? (
        <>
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
          {g.neverPaysOff && (
            <p role="alert" className="mt-2 text-sm font-medium text-danger">
              At this month’s amounts the interest outruns the payments.
            </p>
          )}
          {points.length > 1 && <GroupChart title={title} g={g} />}
        </>
      ) : (
        empty && <p className="mt-2 text-xs text-ink-soft">{empty}</p>
      )}
      {/* Past payments on their own page, like interest's (DECISIONS.md 240). */}
      <CardLink href="#/transactions?type=debt&back=debt">Past payments</CardLink>
    </section>
  )
}

/**
 * The total (the thick ink line) and each card's or loan's balance (thin, in the fixed series colors): the last year
 * solid, then this month's amounts carried forward dashed, up to the cards' combined limit. The legend names each line
 * and, on hover or touch, shows that month's values.
 */
function GroupChart({ title, g }: { title: string; g: DebtGroup }) {
  const [hover, setHover] = useState<number | null>(null)
  const points = [...g.past, ...g.projection]
  const now = g.past.length
  const many = g.series.length > 1
  const W = 340
  const H = 160
  const pad = { l: 44, r: 8, t: 10, b: 22 }
  const max = Math.max(...points.map((p) => p.totalCents), 1)
  // The top is the cards' combined limit (DECISIONS.md 345), unless something's over it.
  const top = g.limitCents && g.limitCents >= max ? g.limitCents : niceCeil(max)
  const x = (i: number) => pad.l + (i / (points.length - 1)) * (W - pad.l - pad.r)
  const y = (c: number) => pad.t + (1 - Math.max(0, c) / top) * (H - pad.t - pad.b)
  const path = (value: (p: (typeof points)[number]) => number, from: number, to: number) =>
    points
      .slice(from, to + 1)
      .map((p, k) => `${k === 0 ? 'M' : 'L'}${x(from + k).toFixed(1)},${y(value(p)).toFixed(1)}`)
      .join('')
  const lines = (value: (p: (typeof points)[number]) => number) => ({
    past: now > 0 ? path(value, 0, now) : '',
    ahead: path(value, now, points.length - 1),
  })
  const total = lines((p) => p.totalCents)
  const perAccount = many ? g.series.map((_, k) => lines((p) => p.byAccount[k] ?? 0)) : []
  const yearTicks = points.map((p, i) => ({ p, i })).filter(({ p, i }) => i > 0 && p.month.endsWith('-01-01'))
  const ticks = yearTicks.length > 6 ? yearTicks.filter((_, k) => k % Math.ceil(yearTicks.length / 6) === 0) : yearTicks
  const h = hover === null ? null : points[hover]
  const last = points[points.length - 1]

  function onMove(e: React.PointerEvent<SVGSVGElement>) {
    const box = e.currentTarget.getBoundingClientRect()
    const px = ((e.clientX - box.left) / box.width) * W
    const i = Math.round(((px - pad.l) / (W - pad.l - pad.r)) * (points.length - 1))
    setHover(Math.max(0, Math.min(points.length - 1, i)))
  }

  return (
    <figure className="mt-3">
      <figcaption className="flex items-baseline justify-between gap-3 text-xs text-ink-soft">
        <span>{now > 0 ? 'The last year, then at this month’s amounts' : 'At this month’s amounts'}</span>
        <span className="tabular-nums" aria-live="polite">
          {h ? `${formatMonth(h.month)}: ${formatCents(h.totalCents)}` : ''}
        </span>
      </figcaption>
      <svg
        viewBox={`0 0 ${W} ${H}`}
        className="mt-2 w-full touch-none select-none"
        role="img"
        aria-label={`${title}: ${formatCents(points[0].totalCents)} at the start, ${formatCents(g.owedCents)} now, ${
          last.totalCents === 0 ? `paid off by ${formatMonth(last.month)}` : `${formatCents(last.totalCents)} by ${formatMonth(last.month)}`
        } at this month’s amounts.${g.limitCents ? ` Credit limit ${formatCents(g.limitCents)}.` : ''}`}
        onPointerMove={onMove}
        onPointerDown={onMove}
        onPointerLeave={() => setHover(null)}
      >
        {[0, 0.5, 1].map((f) => (
          <g key={f}>
            <line x1={pad.l} x2={W - pad.r} y1={y(top * f)} y2={y(top * f)} className="stroke-slate-200" strokeWidth={1} />
            <text x={pad.l - 6} y={y(top * f) + 3} textAnchor="end" className="fill-slate-500 text-[10px] tabular-nums">
              {shortMoney(top * f)}
            </text>
          </g>
        ))}
        {g.limitCents && g.limitCents >= max ? (
          <text x={W - pad.r} y={y(top) + 11} textAnchor="end" className="fill-slate-500 text-[10px]">
            Limit
          </text>
        ) : null}
        {perAccount.map((l, k) => (
          <g key={g.series[k].id} style={{ stroke: seriesColor(k) }} fill="none" strokeWidth={1.5} strokeLinejoin="round" strokeLinecap="round">
            {l.past && <path d={l.past} />}
            <path d={l.ahead} strokeDasharray="4 3" />
          </g>
        ))}
        <g className="stroke-ink" fill="none" strokeWidth={2.5} strokeLinejoin="round" strokeLinecap="round">
          {total.past && <path d={total.past} />}
          <path d={total.ahead} strokeDasharray={now > 0 ? '6 4' : undefined} />
        </g>
        {now > 0 && (
          <g>
            <line x1={x(now)} x2={x(now)} y1={pad.t} y2={y(0)} className="stroke-slate-300" strokeWidth={1} />
            <text x={x(now) + 3} y={pad.t + 8} className="fill-slate-500 text-[10px]">
              Now
            </text>
          </g>
        )}
        {ticks.map(({ p, i }) => (
          <text key={p.month} x={x(i)} y={H - 6} textAnchor="middle" className="fill-slate-500 text-[10px]">
            {p.month.slice(0, 4)}
          </text>
        ))}
        {h && hover !== null && (
          <g>
            <line x1={x(hover)} x2={x(hover)} y1={pad.t} y2={y(0)} className="stroke-slate-400" strokeWidth={1} strokeDasharray="3 3" />
            {many &&
              g.series.map((sr, k) => (
                <circle key={sr.id} cx={x(hover)} cy={y(h.byAccount[k] ?? 0)} r={3.5} style={{ fill: seriesColor(k) }} className="stroke-surface" strokeWidth={2} />
              ))}
            <circle cx={x(hover)} cy={y(h.totalCents)} r={4} className="fill-ink stroke-surface" strokeWidth={2} />
          </g>
        )}
      </svg>
      {many && (
        <ul className="mt-2 grid grid-cols-1 gap-x-4 gap-y-1 text-xs sm:grid-cols-2" aria-label="Lines">
          <li className="flex items-center gap-1.5">
            <span className="h-[3px] w-4 shrink-0 rounded-full bg-ink" aria-hidden />
            <span className="min-w-0 flex-1 truncate font-medium">Total</span>
            {h && <span className="tabular-nums font-medium">{formatCents(h.totalCents)}</span>}
          </li>
          {g.series.map((sr, k) => (
            <li key={sr.id} className="flex items-center gap-1.5">
              <span className="h-[2px] w-4 shrink-0 rounded-full" style={{ background: seriesColor(k) }} aria-hidden />
              <span className="min-w-0 flex-1 truncate text-ink-soft">{sr.name}</span>
              {h && <span className="tabular-nums text-ink-soft">{formatCents(h.byAccount[k] ?? 0)}</span>}
            </li>
          ))}
        </ul>
      )}
    </figure>
  )
}

/** A round axis top at or above the max: 1, 1.5, 2, 2.5, 3, 4, 5, 6 or 8 × a power of ten. */
function niceCeil(cents: number) {
  const dollars = cents / 100
  const pow = 10 ** Math.floor(Math.log10(dollars))
  const step = [1, 1.5, 2, 2.5, 3, 4, 5, 6, 8, 10].map((m) => m * pow).find((v) => v >= dollars) ?? 10 * pow
  return step * 100
}

function shortMoney(cents: number) {
  const d = cents / 100
  return d >= 1000 ? `$${(d / 1000).toFixed(d % 1000 === 0 ? 0 : 1)}k` : `$${Math.round(d)}`
}
