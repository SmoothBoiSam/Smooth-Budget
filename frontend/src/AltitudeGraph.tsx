import { useState } from 'react'
import type { Rating, RideProfile, ServicePlan, Timing } from './api'
import { Card, Pill } from './ui'

// The altitude graph (L13, DECISIONS.md 431): the planned climb, cruise and descent, the turbulence forecasts and pilot
// reports along the route at their levels, the live line while the flight is in the air, and where the service fits. One
// axis (altitude) over the flight from takeoff to landing; the ride's three levels wear the status colors and say their
// names in the legend, so color is never the only sign.

const W = 320
const H = 150
const PAD = { left: 34, right: 8, top: 10, bottom: 22 }
const RATE: Record<Rating, { fill: string; text: string }> = {
  smooth: { fill: 'var(--color-good)', text: 'Smooth' },
  light: { fill: 'var(--color-gold)', text: 'Light chop' },
  moderate: { fill: 'var(--color-danger)', text: 'Moderate or worse' },
}
const tone = (r: Rating) => (r === 'moderate' ? ('danger' as const) : r === 'light' ? ('todo' as const) : ('good' as const))
const fl = (feet: number) => (feet >= 18_000 ? `FL${Math.round(feet / 100)}` : `${Math.round(feet / 1000)}k`)

type Tip = { x: number; y: number; text: string } | null

export function AltitudeGraph({ profile, timing, plan }: { profile: RideProfile; timing: Timing; plan?: ServicePlan | null }) {
  const [tip, setTip] = useState<Tip>(null)
  // Up to 8,000 ft over cruise: weather far above the flight doesn't touch it, and would squash the profile.
  const top = profile.cruiseFeet + 8000
  const points = profile.points.filter((p) => p.feet <= top)
  const bands = profile.bands.filter((b) => b.lowFeet < top)
  const iw = W - PAD.left - PAD.right
  const ih = H - PAD.top - PAD.bottom
  const x = (along: number) => PAD.left + Math.max(0, Math.min(1, along)) * iw
  const y = (feet: number) => PAD.top + ih - (Math.max(0, Math.min(top, feet)) / top) * ih
  const off = Date.parse(profile.offUtc)
  const on = Date.parse(profile.onUtc)
  const alongAt = (ms: number) => (ms - off) / Math.max(1, on - off)
  const planned = [{ along: 0, feet: 0 }, ...profile.slices, { along: 1, feet: 0 }]
  const live = profile.track.map((p) => ({ along: alongAt(Date.parse(p.utc)), feet: p.feet })).filter((p) => p.along >= -0.05 && p.along <= 1.05)
  const path = (pts: { along: number; feet: number }[]) => pts.map((p, i) => `${i ? 'L' : 'M'}${x(p.along).toFixed(1)},${y(p.feet).toFixed(1)}`).join(' ')
  // The service window: after the climb, before the descent.
  const air = Math.max(10, (on - off) / 60_000)
  const svcFrom = Math.min(0.9, timing.climb / air)
  const svcTo = Math.max(svcFrom, 1 - timing.descent / air)
  const sliceW = iw / Math.max(1, profile.slices.length)
  const levels = [0, Math.round(profile.cruiseFeet / 2 / 1000) * 1000, profile.cruiseFeet]

  return (
    <div className="relative">
      <svg viewBox={`0 0 ${W} ${H}`} className="w-full" role="img" aria-label={`Altitude profile: cruise ${fl(profile.cruiseFeet)}. ${profile.why}`}>
        {/* The ride at each slice, a thin strip along the bottom. */}
        {profile.slices.map((s, i) => (
          <rect key={i} x={PAD.left + i * sliceW + 0.5} y={H - PAD.bottom + 4} width={Math.max(1, sliceW - 1)} height={5} rx={1.5} style={{ fill: RATE[s.rating].fill }}>
            <title>{RATE[s.rating].text}</title>
          </rect>
        ))}
        {/* Recessive grid: the ground, half way, and cruise. */}
        {levels.map((f) => (
          <g key={f}>
            <line x1={PAD.left} x2={W - PAD.right} y1={y(f)} y2={y(f)} className="stroke-ink/10" strokeWidth={1} />
            <text x={PAD.left - 4} y={y(f) + 3} textAnchor="end" className="fill-ink-soft text-[9px]">
              {f === 0 ? '0' : fl(f)}
            </text>
          </g>
        ))}
        {/* Where the service fits. */}
        {plan && svcTo > svcFrom && (
          <g>
            <rect x={x(svcFrom)} y={PAD.top} width={x(svcTo) - x(svcFrom)} height={ih} className="fill-accent/[0.06]" />
            <text x={(x(svcFrom) + x(svcTo)) / 2} y={PAD.top + 9} textAnchor="middle" className="fill-ink-soft text-[9px]">
              Service
            </text>
          </g>
        )}
        {/* Turbulence forecasts at their levels. */}
        {bands.map((b, i) => {
          const y1 = y(Math.min(b.highFeet, top))
          const y2 = y(b.lowFeet)
          return (
            <rect
              key={`b${i}`}
              x={x(b.from)}
              y={y1}
              width={Math.max(3, x(b.to) - x(b.from))}
              height={Math.max(2, y2 - y1)}
              rx={3}
              style={{ fill: RATE[b.rating].fill, fillOpacity: 0.18, stroke: RATE[b.rating].fill, strokeOpacity: 0.5 }}
              strokeWidth={1}
              onPointerEnter={() => setTip({ x: x((b.from + b.to) / 2), y: y1, text: `${b.text} · ${fl(b.lowFeet)} to ${fl(b.highFeet)}` })}
              onPointerLeave={() => setTip(null)}
            >
              <title>{b.text}</title>
            </rect>
          )
        })}
        {/* The planned profile, then the live line over it. */}
        <path d={path(planned)} fill="none" className="stroke-ink-soft" strokeWidth={2} strokeDasharray="4 3" strokeLinejoin="round" />
        {live.length > 1 && <path d={path(live)} fill="none" className="stroke-accent" strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />}
        {live.length > 0 && <circle cx={x(live[live.length - 1].along)} cy={y(live[live.length - 1].feet)} r={4} className="fill-accent stroke-surface" strokeWidth={2} />}
        {/* Pilot reports at their altitude, with a hit area bigger than the dot. */}
        {points.map((p, i) => (
          <g key={`p${i}`} onPointerEnter={() => setTip({ x: x(p.along), y: y(p.feet), text: p.text })} onPointerLeave={() => setTip(null)}>
            <circle cx={x(p.along)} cy={y(p.feet)} r={9} fill="transparent" />
            <circle cx={x(p.along)} cy={y(p.feet)} r={4} style={{ fill: RATE[p.rating].fill }} className="stroke-surface" strokeWidth={2}>
              <title>{p.text}</title>
            </circle>
          </g>
        ))}
        <text x={PAD.left} y={H - 2} className="fill-ink-soft text-[9px]">
          Takeoff
        </text>
        <text x={W - PAD.right} y={H - 2} textAnchor="end" className="fill-ink-soft text-[9px]">
          Landing
        </text>
      </svg>
      {tip && (
        <span
          className="pointer-events-none absolute z-10 max-w-[70%] -translate-x-1/2 -translate-y-full rounded-xl bg-surface px-2 py-1 text-[11px] shadow ring-1 ring-ink/10"
          style={{ left: `${(tip.x / W) * 100}%`, top: `${(tip.y / H) * 100}%` }}
        >
          {tip.text}
        </span>
      )}
      <div className="mt-1 flex flex-wrap gap-x-3 gap-y-1 text-[11px] text-ink-soft">
        <span className="flex items-center gap-1">
          <span className="inline-block h-0 w-4 border-t-2 border-dashed border-ink-soft" /> Planned{profile.cruiseFiled ? '' : ' (estimated)'}
        </span>
        {live.length > 1 && (
          <span className="flex items-center gap-1">
            <span className="inline-block h-0.5 w-4 bg-accent" /> Live
          </span>
        )}
        {(['smooth', 'light', 'moderate'] as Rating[]).map((r) => (
          <span key={r} className="flex items-center gap-1">
            <span className="inline-block size-2.5 rounded-full" style={{ background: RATE[r].fill }} /> {RATE[r].text}
          </span>
        ))}
      </div>
    </div>
  )
}

/** The ride estimate with the graph, for the flight's page and the Now section. */
export function RideCard({ profile, timing, plan }: { profile: RideProfile; timing: Timing; plan?: ServicePlan | null }) {
  return (
    <Card title="Ride">
      <div className="px-5 pb-4">
        <p className="flex flex-wrap items-center gap-2 text-sm">
          <Pill tone={tone(profile.rating)}>{RATE[profile.rating].text}</Pill>
          <span className="text-ink-soft">Cruise {fl(profile.cruiseFeet)}{profile.cruiseFiled ? '' : ', estimated'}</span>
        </p>
        <p className="mt-1 text-xs text-ink-soft">{profile.why} An estimate from forecasts and reports, not a promise.</p>
        <div className="mt-3">
          <AltitudeGraph profile={profile} timing={timing} plan={plan} />
        </div>
        {plan?.turbulenceNote && <p className="mt-2 rounded-2xl bg-gold/15 px-3 py-2 text-xs font-semibold text-gold-ink">{plan.turbulenceNote}</p>}
      </div>
    </Card>
  )
}
