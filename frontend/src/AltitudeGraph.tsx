import { useId, useState } from 'react'
import type { Rating, RideProfile } from './api'
import { Card } from './ui'

// The altitude graph (L13, DECISIONS.md 431, 443): the planned climb, cruise and descent, the turbulence forecasts and pilot
// reports along the route at their levels, and the live line while the flight is in the air. One axis (altitude) over the
// flight from takeoff to landing. Forecasts are soft clouds that fade at their edges and build up where they overlap; pilot
// reports glow in front of them; the ride along the bottom is one bar whose colors blend. The ride's three levels wear the
// status colors and say their names in the legend, so color is never the only sign.

const W = 320
const H = 150
const PAD = { left: 34, right: 8, top: 10, bottom: 22 }
const RATE: Record<Rating, { fill: string; text: string }> = {
  smooth: { fill: 'var(--color-good)', text: 'Smooth' },
  light: { fill: 'var(--color-gold)', text: 'Light chop' },
  moderate: { fill: 'var(--color-danger)', text: 'Moderate or worse' },
}
const fl = (feet: number) => (feet >= 18_000 ? `FL${Math.round(feet / 100)}` : `${Math.round(feet / 1000)}k`)

type Tip = { x: number; y: number; text: string } | null
/** The plane now (L13): how far along from takeoff to landing, how high, and the trail it has flown. */
export type GraphLive = { along: number; feet: number | null; track?: { utc: string; feet: number }[] } | null

export function AltitudeGraph({ profile, live: now = null }: { profile: RideProfile; live?: GraphLive }) {
  const [tip, setTip] = useState<Tip>(null)
  const uid = useId().replace(/:/g, '')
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
  // The trail from the position when it's newer than the briefing's.
  const flown = now?.track && now.track.length >= profile.track.length ? now.track : profile.track
  const live = flown.map((p) => ({ along: alongAt(Date.parse(p.utc)), feet: p.feet })).filter((p) => p.along >= -0.05 && p.along <= 1.05)
  // Where the plane is now: its altitude, else the planned profile at that point.
  const plannedAt = (a: number) => {
    const i = planned.findIndex((p) => p.along >= a)
    if (i <= 0) return planned[Math.max(0, i)].feet
    const [p, q] = [planned[i - 1], planned[i]]
    return p.feet + ((q.feet - p.feet) * (a - p.along)) / Math.max(0.0001, q.along - p.along)
  }
  const marker = now ? { x: x(now.along), y: y(now.feet ?? plannedAt(now.along)) } : null
  const path = (pts: { along: number; feet: number }[]) => pts.map((p, i) => `${i ? 'L' : 'M'}${x(p.along).toFixed(1)},${y(p.feet).toFixed(1)}`).join(' ')
  // The ride along the bottom: one bar, each slice's color at its middle, blending into the next.
  const slices = profile.slices.length
  const levels = [0, Math.round(profile.cruiseFeet / 2 / 1000) * 1000, profile.cruiseFeet]

  return (
    <div className="relative">
      <svg viewBox={`0 0 ${W} ${H}`} className="w-full" role="img" aria-label={`Altitude profile: cruise ${fl(profile.cruiseFeet)}. ${profile.why}`}>
        <defs>
          <linearGradient id={`ride${uid}`} x1="0" x2="1" y1="0" y2="0">
            {profile.slices.map((s, i) => (
              <stop key={i} offset={slices > 1 ? i / (slices - 1) : 0} style={{ stopColor: RATE[s.rating].fill }} />
            ))}
          </linearGradient>
          {(['smooth', 'light', 'moderate'] as Rating[]).map((r) => (
            <radialGradient key={r} id={`glow${r}${uid}`}>
              <stop offset="0" style={{ stopColor: RATE[r].fill, stopOpacity: 0.95 }} />
              <stop offset="0.35" style={{ stopColor: RATE[r].fill, stopOpacity: 0.7 }} />
              <stop offset="1" style={{ stopColor: RATE[r].fill, stopOpacity: 0 }} />
            </radialGradient>
          ))}
          {/* Forecast areas fade out at their edges, and into each other where they overlap. */}
          <filter id={`soft${uid}`} filterUnits="userSpaceOnUse" x={0} y={0} width={W} height={H}>
            <feGaussianBlur stdDeviation={6} />
          </filter>
          {/* The plot area with soft edges, so a cloud running past the top or the ends fades out there too. */}
          <filter id={`edge${uid}`} filterUnits="userSpaceOnUse" x={0} y={0} width={W} height={H}>
            <feGaussianBlur stdDeviation={4} />
          </filter>
          <mask id={`plot${uid}`} maskUnits="userSpaceOnUse" x={0} y={0} width={W} height={H}>
            <rect x={PAD.left + 4} y={PAD.top + 4} width={iw - 8} height={ih - 4} fill="white" filter={`url(#edge${uid})`} />
          </mask>
        </defs>
        {slices > 0 && <rect x={PAD.left} y={H - PAD.bottom + 4} width={iw} height={5} rx={2.5} fill={`url(#ride${uid})`} aria-hidden />}
        {/* Recessive grid: the ground, half way, and cruise. */}
        {levels.map((f) => (
          <g key={f}>
            <line x1={PAD.left} x2={W - PAD.right} y1={y(f)} y2={y(f)} className="stroke-ink/10" strokeWidth={1} />
            <text x={PAD.left - 4} y={y(f) + 3} textAnchor="end" className="fill-ink-soft text-[9px]">
              {f === 0 ? '0' : fl(f)}
            </text>
          </g>
        ))}
        {/* Turbulence forecasts at their levels: soft clouds, see-through so overlaps build up, blurred so no edge shows. */}
        <g>
          <g mask={`url(#plot${uid})`}>
          <g filter={`url(#soft${uid})`}>
            {bands.map((b, i) => {
              const y1 = y(Math.min(b.highFeet, top))
              const y2 = y(b.lowFeet)
              return <rect key={`b${i}`} x={x(b.from)} y={y1} width={Math.max(4, x(b.to) - x(b.from))} height={Math.max(4, y2 - y1)} style={{ fill: RATE[b.rating].fill, fillOpacity: 0.28 }} />
            })}
          </g>
          </g>
          {/* What each one is, on hover or tap: invisible hit areas over the clouds. */}
          {bands.map((b, i) => {
            const y1 = y(Math.min(b.highFeet, top))
            const y2 = y(b.lowFeet)
            return (
              <rect
                key={`h${i}`}
                x={x(b.from)}
                y={y1}
                width={Math.max(4, x(b.to) - x(b.from))}
                height={Math.max(4, y2 - y1)}
                fill="transparent"
                onPointerEnter={() => setTip({ x: x((b.from + b.to) / 2), y: y1, text: `${b.text} · ${fl(b.lowFeet)} to ${fl(b.highFeet)}` })}
                onPointerLeave={() => setTip(null)}
              >
                <title>{b.text}</title>
              </rect>
            )
          })}
        </g>
        {/* The planned profile, then the live line over it. */}
        <path d={path(planned)} fill="none" className="stroke-ink-soft" strokeWidth={2} strokeDasharray="4 3" strokeLinejoin="round" />
        {live.length > 1 && <path d={path(live)} fill="none" className="stroke-accent" strokeWidth={2} strokeLinejoin="round" strokeLinecap="round" />}
        {!marker && live.length > 0 && <circle cx={x(live[live.length - 1].along)} cy={y(live[live.length - 1].feet)} r={4} className="fill-accent stroke-surface" strokeWidth={2} />}
        {/* The plane now: a line down the graph and the plane at its altitude, turned to climb or descend with the profile. */}
        {marker && (
          <g aria-hidden>
            <line x1={marker.x} x2={marker.x} y1={PAD.top} y2={H - PAD.bottom} className="stroke-accent" strokeWidth={1.25} strokeDasharray="2 2" />
            <g transform={`translate(${marker.x} ${marker.y}) rotate(90) scale(0.95) translate(-12 -12)`}>
              <path
                d="M12 2c.8 0 1.4.7 1.4 1.6v5.3l7.6 4.6v2l-7.6-2.4v4.6l2.2 1.7v1.6L12 20l-3.6 1v-1.6l2.2-1.7v-4.6L3 15.5v-2l7.6-4.6V3.6C10.6 2.7 11.2 2 12 2z"
                className="fill-accent stroke-surface"
                strokeWidth={1.5}
              />
            </g>
          </g>
        )}
        {/* Pilot reports at their altitude, in front: a small glow that fades into what's around it, no outline. */}
        {points.map((p, i) => (
          <g key={`p${i}`} onPointerEnter={() => setTip({ x: x(p.along), y: y(p.feet), text: p.text })} onPointerLeave={() => setTip(null)}>
            <circle cx={x(p.along)} cy={y(p.feet)} r={7} fill={`url(#glow${p.rating}${uid})`}>
              <title>{p.text}</title>
            </circle>
            <circle cx={x(p.along)} cy={y(p.feet)} r={9} fill="transparent" />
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
        {(live.length > 1 || marker) && (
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

/** The altitude graph with the cruise level, for the flight's page and the Now section. */
export function RideCard({ profile, live = null }: { profile: RideProfile; live?: GraphLive }) {
  return (
    <Card title="Ride">
      <div className="p-5">
        <p className="text-sm text-ink-soft">
          Cruise <span className="font-semibold text-ink">{fl(profile.cruiseFeet)}</span>
          {profile.cruiseFiled ? '' : ', estimated'}
        </p>
        <div className="mt-3">
          <AltitudeGraph profile={profile} live={live} />
        </div>
      </div>
    </Card>
  )
}
