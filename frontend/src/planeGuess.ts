import type { PlanePosition } from './api'
import type { Spot } from './FlightsMap'

// Where the plane probably is (DECISIONS.md 465), offline or between updates: from the last real position (else the airport
// it left, at takeoff), along the rest of the route, so it reaches the airport at the expected landing.

const nm = (a: Spot, b: Spot) => {
  const r = Math.PI / 180
  const dLat = (b.lat - a.lat) * r
  const dLon = (b.lon - a.lon) * r
  const h = Math.sin(dLat / 2) ** 2 + Math.cos(a.lat * r) * Math.cos(b.lat * r) * Math.sin(dLon / 2) ** 2
  return 2 * 3440 * Math.asin(Math.min(1, Math.sqrt(h)))
}

/** A point a fraction of the way along a path of points. */
function alongPath(path: Spot[], f: number): Spot {
  const legs = path.slice(1).map((p, i) => nm(path[i], p))
  const total = legs.reduce((a, b) => a + b, 0)
  if (total <= 0) return path[path.length - 1]
  let left = Math.max(0, Math.min(1, f)) * total
  for (let i = 0; i < legs.length; i++) {
    if (left <= legs[i] || i === legs.length - 1) {
      const k = legs[i] > 0 ? Math.min(1, left / legs[i]) : 1
      return { lat: path[i].lat + (path[i + 1].lat - path[i].lat) * k, lon: path[i].lon + (path[i + 1].lon - path[i].lon) * k }
    }
    left -= legs[i]
  }
  return path[path.length - 1]
}

export type PlaneGuess = { at: Spot; since: number }

/**
 * The guess, or null when there's no need for one (a position under two minutes old moves on by itself) or nothing to go
 * on. `route` is the filed route's waypoints (else empty); `offMs` and `onMs` are takeoff and the expected landing.
 */
export function guessPlane(pos: PlanePosition | null, route: Spot[], from: Spot | null, to: Spot | null, offMs: number, onMs: number, now: number): PlaneGuess | null {
  if (!to || now <= offMs || now >= onMs) return null
  const last = pos && !pos.onGround ? { at: { lat: pos.lat, lon: pos.lon }, t: Date.parse(pos.seenUtc) } : from ? { at: from, t: offMs } : null
  if (!last || now - last.t < 2 * 60_000 || last.t >= onMs) return null
  // The rest of the way: the route's points nearer the airport than the plane was, in order, then the airport.
  const toGo = nm(last.at, to)
  const ahead = route.filter((p) => nm(p, to) < toGo)
  const f = (now - Math.max(offMs, last.t)) / Math.max(60_000, onMs - Math.max(offMs, last.t))
  return { at: alongPath([last.at, ...ahead, to], f), since: last.t }
}
