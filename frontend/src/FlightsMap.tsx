import { useEffect, useRef, useState } from 'react'
import type { GeoJSONSource, Map as MapLibreMap, Marker } from 'maplibre-gl'

// Flights' maps (plan 5.4, D9, DECISIONS.md 392, 440): MapLibre GL with OpenFreeMap's free vector tiles (no key, no cost), in
// color: the Liberty style, darkened with its hues kept in dark mode. Never satellite.
// The library loads only when a map is on screen, so the rest of the app stays light.

export type Spot = { lat: number; lon: number }
/**
 * A flight between two airports. today: today's flights on a trip (blue, drawn on top); other: the trip's other days
 * (gray); plan: a flight's planned route (gray, dotted); route: a route on the stats map (blue, wider for more flights).
 */
export type MapLine = { from: Spot; to: Spot; kind?: 'today' | 'other' | 'plan' | 'route'; times?: number }
/** A plane on the map (L7): it moves without redrawing anything else. */
export type MapPlane = { at: Spot; track: number | null; label: string }

// Iowa State's free NEXRAD radar mosaic tiles (Iowa Environmental Mesonet), credited on the map.
const RADAR = 'https://mesonet.agron.iastate.edu/cache/tile.py/1.0.0/nexrad-n0q-900913/{z}/{x}/{y}.png'
const BLUE = '#2f74ec'
const GRAY = '#8d93a1'
const KIND_ORDER = { other: 0, plan: 1, route: 2, today: 3 } as const

export type MapPin = {
  at: Spot
  label: string
  /** airport: a code in a dot; hotel: a blue pin; place: a saved place, a small green pin; visit: an airport sized by visits. */
  kind: 'airport' | 'hotel' | 'place' | 'visit'
  size?: number
  href?: string
  title?: string
}

const STYLE = 'https://tiles.openfreemap.org/styles/liberty'

// Dark mode (DECISIONS.md 440): the same color style, each color made dark with its hue kept, so water stays blue and parks
// green. Fills and the ground go very dark, lines a little lighter so roads and borders show, labels light on a dark halo.
const scratch = typeof document !== 'undefined' ? document.createElement('canvas').getContext('2d') : null
function hsl(color: string): [number, number, number, number] | null {
  if (!scratch || typeof CSS === 'undefined' || !CSS.supports('color', color)) return null
  scratch.fillStyle = '#000'
  scratch.fillStyle = color
  const v = scratch.fillStyle // "#rrggbb" or "rgba(r, g, b, a)"
  const n = v.startsWith('#') ? [1, 3, 5].map((i) => parseInt(v.slice(i, i + 2), 16)).concat(1) : (v.match(/[\d.]+/g) ?? []).map(Number)
  if (n.length < 3) return null
  const [r, g, b] = n.slice(0, 3).map((x) => x / 255)
  const max = Math.max(r, g, b)
  const min = Math.min(r, g, b)
  const l = (max + min) / 2
  const d = max - min
  const sat = d === 0 ? 0 : d / (1 - Math.abs(2 * l - 1))
  const h = d === 0 ? 0 : max === r ? 60 * (((g - b) / d) % 6) : max === g ? 60 * ((b - r) / d + 2) : 60 * ((r - g) / d + 4)
  return [(h + 360) % 360, sat, l, n[3] ?? 1]
}
function night(value: unknown, kind: 'fill' | 'line' | 'text' | 'halo'): unknown {
  if (typeof value === 'string') {
    const c = hsl(value)
    if (!c) return value
    const [h, sat, l, alpha] = c
    const L = kind === 'fill' ? 0.07 + 0.13 * l : kind === 'line' ? 0.16 + 0.24 * l : kind === 'text' ? 0.78 : 0.07
    const S = Math.min(kind === 'text' ? 0.15 : 0.55, sat)
    return `hsla(${h.toFixed(0)}, ${(S * 100).toFixed(0)}%, ${(L * 100).toFixed(0)}%, ${alpha})`
  }
  if (Array.isArray(value)) return value.map((x, i) => (i === 0 && typeof x === 'string' ? x : night(x, kind)))
  // An older zoom function: { stops: [[zoom, color], …] }.
  if (value && typeof value === 'object' && 'stops' in value) {
    const fn = value as { stops: [unknown, unknown][] }
    return { ...fn, stops: fn.stops.map(([z, c]) => [z, night(c, kind)]) }
  }
  return value
}
const NIGHT_PAINT: [string, 'fill' | 'line' | 'text' | 'halo'][] = [
  ['background-color', 'fill'],
  ['fill-color', 'fill'],
  ['fill-outline-color', 'fill'],
  ['fill-extrusion-color', 'fill'],
  ['line-color', 'line'],
  ['text-color', 'text'],
  ['text-halo-color', 'halo'],
  ['icon-color', 'text'],
]
function darken(m: MapLibreMap) {
  for (const layer of m.getStyle().layers ?? []) {
    try {
      if (layer.type === 'raster') {
        m.setPaintProperty(layer.id, 'raster-brightness-max', 0.3)
        continue
      }
      for (const [prop, kind] of NIGHT_PAINT) {
        const v = (layer.paint as Record<string, unknown> | undefined)?.[prop]
        if (v !== undefined) m.setPaintProperty(layer.id, prop as 'fill-color', night(v, kind) as string, { validate: false })
      }
    } catch (e) {
      console.warn('map layer', layer.id, e)
    }
  }
}
/**
 * Midnight Navy (DECISIONS.md 453): the dark map's own palette, set on top of the darkened style. Deep navy water, charcoal
 * land, roads a step lighter, soft gray borders, muted labels. The low-zoom relief raster is hidden, so the land stays flat.
 */
const MIDNIGHT = {
  land: '#14171d',
  cover: '#171b22',
  water: '#0c1c33',
  waterway: '#123056',
  building: '#1d2129',
  road: '#2a313c',
  major: '#3b4555',
  casing: '#14171d',
  border: '#5d6677',
  aeroway: '#262b34',
  text: '#aeb7c4',
  waterText: '#5d7fae',
  halo: '#0e1116',
}
function midnight(m: MapLibreMap) {
  const set = (id: string, prop: string, value: string) => m.setPaintProperty(id, prop as 'fill-color', value, { validate: false })
  for (const layer of m.getStyle().layers ?? []) {
    const id = layer.id
    try {
      if (layer.type === 'raster') {
        if (id !== 'radar' && id !== 'areas') m.setLayoutProperty(id, 'visibility', 'none')
      } else if (layer.type === 'background') set(id, 'background-color', MIDNIGHT.land)
      else if (layer.type === 'fill') {
        if (/water/.test(id)) set(id, 'fill-color', MIDNIGHT.water)
        else if (/building/.test(id)) set(id, 'fill-color', MIDNIGHT.building)
        else if (/aeroway/.test(id)) set(id, 'fill-color', MIDNIGHT.aeroway)
        else if (/land|park|natural/.test(id)) set(id, 'fill-color', MIDNIGHT.cover)
      } else if (layer.type === 'line') {
        if (/waterway|water/.test(id)) set(id, 'line-color', MIDNIGHT.waterway)
        else if (/boundary/.test(id)) set(id, 'line-color', MIDNIGHT.border)
        else if (/aeroway/.test(id)) set(id, 'line-color', MIDNIGHT.aeroway)
        else if (/casing/.test(id)) set(id, 'line-color', MIDNIGHT.casing)
        else if (/road|bridge|tunnel|highway/.test(id)) set(id, 'line-color', /motorway|trunk|primary/.test(id) ? MIDNIGHT.major : MIDNIGHT.road)
      } else if (layer.type === 'symbol') {
        set(id, 'text-color', /water|ocean|sea|lake/.test(id) ? MIDNIGHT.waterText : MIDNIGHT.text)
        set(id, 'text-halo-color', MIDNIGHT.halo)
      }
    } catch {
      // a layer without that paint
    }
  }
}
const isDark = () => document.documentElement.classList.contains('dark')

function lineData(lines: MapLine[]) {
  return {
    type: 'FeatureCollection' as const,
    // Later features draw on top: today's flights last.
    features: [...lines]
      .sort((a, b) => KIND_ORDER[a.kind ?? 'route'] - KIND_ORDER[b.kind ?? 'route'])
      .map((l) => ({
        type: 'Feature' as const,
        properties: { kind: l.kind ?? 'route', width: Math.min(6, 1.5 + (l.times ?? 1) * 0.35) },
        geometry: { type: 'LineString' as const, coordinates: [[l.from.lon, l.from.lat], [l.to.lon, l.to.lat]] }, // straight, airport to airport
      })),
  }
}

/** Where the plane has flown (L13): one line through the points. */
/** A pilot report on the map (L13): where, and how rough. */
/** seenUtc: when the pilot reported it; the dot fades as it ages, like the ride graph's (DECISIONS.md 455, 457). */
export type MapReport = { lat: number; lon: number; rating: 'smooth' | 'light' | 'moderate' | 'severe'; seenUtc?: string | null }
/** A pilot report's dot: solid when new, faint at 90 minutes, the same as the ride graph. */
const reportOpacity = (seenUtc: string | null | undefined, now: number) =>
  seenUtc ? Math.max(0.2, 1 - (0.8 * Math.max(0, (now - Date.parse(seenUtc)) / 60_000)) / 90) : 1
const REPORT_COLOR = ['match', ['get', 'rating'], 'severe', '#9333ea', 'moderate', '#dc2626', 'light', '#f2b53a', '#23885a']

/** A weather advisory on the map (DECISIONS.md 473): its corners as [lon, lat] and how rough. */
export type MapArea = { area: [number, number][]; rating: MapReport['rating'] }
const AREA_RANK: Record<MapReport['rating'], number> = { smooth: 0, light: 1, moderate: 2, severe: 3 }

const AREA_FILL: Record<MapReport['rating'], string> = { smooth: '#23885a', light: '#f2b53a', moderate: '#dc2626', severe: '#9333ea' }
const AREA_OPACITY = 0.22
const mercY = (lat: number) => Math.log(Math.tan(Math.PI / 4 + (Math.max(-85, Math.min(85, lat)) * Math.PI) / 360))

/**
 * Advisories the way the ride graph draws them (DECISIONS.md 473): one even see-through layer with no border. Each is
 * painted solid onto one picture, the roughest last so it's on top, and the picture is shown see-through, so overlaps
 * never stack into darker shapes. Null when there are none.
 */
function areaImage(areas: MapArea[]): { url: string; coordinates: [[number, number], [number, number], [number, number], [number, number]] } | null {
  const shapes = areas.filter((a) => a.area.length >= 3).sort((a, b) => AREA_RANK[a.rating] - AREA_RANK[b.rating])
  if (shapes.length === 0 || typeof document === 'undefined') return null
  const lons = shapes.flatMap((a) => a.area.map((p) => p[0]))
  const ys = shapes.flatMap((a) => a.area.map((p) => mercY(p[1])))
  const [w, e, s, n] = [Math.min(...lons), Math.max(...lons), Math.min(...ys), Math.max(...ys)]
  if (e - w < 1e-6 || n - s < 1e-6) return null
  // About 1,500 pixels on the long side: sharp enough at any zoom a flight is looked at.
  const scale = 1500 / Math.max(e - w, ((n - s) * 180) / Math.PI)
  const width = Math.max(2, Math.round((e - w) * scale))
  const height = Math.max(2, Math.round(((n - s) * 180 * scale) / Math.PI))
  const canvas = document.createElement('canvas')
  ;[canvas.width, canvas.height] = [width, height]
  const ctx = canvas.getContext('2d')
  if (!ctx) return null
  for (const a of shapes) {
    ctx.fillStyle = AREA_FILL[a.rating]
    ctx.beginPath()
    a.area.forEach(([lon, lat], i) => {
      const x = ((lon - w) / (e - w)) * width
      const y = ((n - mercY(lat)) / (n - s)) * height
      if (i === 0) ctx.moveTo(x, y)
      else ctx.lineTo(x, y)
    })
    ctx.closePath()
    ctx.fill()
  }
  const lat = (y: number) => (Math.atan(Math.sinh(y)) * 180) / Math.PI
  return { url: canvas.toDataURL(), coordinates: [[w, lat(n)], [e, lat(n)], [e, lat(s)], [w, lat(s)]] }
}

/** Puts the advisories' picture on the map under the pilot reports, or takes it off when there are none. */
function drawAreas(m: MapLibreMap, areas: MapArea[]) {
  if (m.getLayer('areas')) m.removeLayer('areas')
  if (m.getSource('areas')) m.removeSource('areas')
  const image = areaImage(areas)
  if (!image) return
  m.addSource('areas', { type: 'image', url: image.url, coordinates: image.coordinates })
  m.addLayer({ id: 'areas', type: 'raster', source: 'areas', paint: { 'raster-opacity': AREA_OPACITY, 'raster-fade-duration': 0 } }, m.getLayer('reports') ? 'reports' : undefined)
}

function reportData(reports: MapReport[]) {
  return {
    type: 'FeatureCollection' as const,
    features: reports.map((p) => ({
      type: 'Feature' as const,
      properties: { rating: p.rating, opacity: reportOpacity(p.seenUtc, Date.now()) },
      geometry: { type: 'Point' as const, coordinates: [p.lon, p.lat] },
    })),
  }
}

function trailData(trail: Spot[]) {
  return {
    type: 'FeatureCollection' as const,
    features: trail.length < 2 ? [] : [{ type: 'Feature' as const, properties: {}, geometry: { type: 'LineString' as const, coordinates: trail.map((p) => [p.lon, p.lat]) } }],
  }
}

/** A location pin, its point at the bottom: the fill, a white edge and a white dot. */
function locationPin(width: number, fill: string) {
  const height = Math.round((width * 36) / 28)
  return `<svg viewBox="0 0 28 36" width="${width}" height="${height}" aria-hidden="true" style="display:block"><path d="M14 1.5C7.1 1.5 1.5 7 1.5 13.8c0 8.6 10.6 19.3 11.6 20.3a1.3 1.3 0 0 0 1.8 0c1-1 11.6-11.7 11.6-20.3C26.5 7 20.9 1.5 14 1.5z" style="fill:${fill}" stroke="#fff" stroke-width="2.5"/><circle cx="14" cy="13.5" r="4.5" fill="#fff"/></svg>`
}

function pinElement(p: MapPin, onOpen?: (href: string) => void) {
  const el = document.createElement(p.href ? 'button' : 'div')
  el.setAttribute('aria-label', p.title ?? p.label)
  if (p.title) el.title = p.title
  if (p.kind === 'visit') {
    const d = Math.round(p.size ?? 14)
    el.className = 'flex items-center justify-center rounded-full border-2 border-white bg-accent/85 text-[9px] font-bold text-white shadow'
    el.style.width = el.style.height = `${d}px`
    if (d >= 26) el.textContent = p.label
  } else if (p.kind === 'airport') {
    el.className = 'rounded-full border-2 border-white bg-accent px-1.5 py-0.5 text-[10px] font-bold leading-none text-white shadow'
    el.textContent = p.label
  } else {
    // Just pins (DECISIONS.md 462): a name on one hid the spot. The hotel is blue; saved places smaller and green.
    const hotel = p.kind === 'hotel'
    if (!p.title) el.title = p.label
    el.className = 'block drop-shadow'
    el.innerHTML = locationPin(hotel ? 28 : 20, hotel ? 'var(--color-accent)' : 'var(--color-good)')
  }
  if (p.href && onOpen) {
    el.addEventListener('click', (e) => {
      e.stopPropagation()
      onOpen(p.href!)
    })
  }
  return el
}

/**
 * An interactive map: pan, zoom and rotate like a maps app. Lines are flights, pins are airports, the hotel and saved places;
 * a flight's map adds the radar, the plane and the trail it has flown. With onPick, a tap on the map picks a spot (to pin a
 * place or the hotel).
 */
export default function FlightsMap({
  lines = [],
  pins = [],
  center,
  zoom,
  height = 240,
  onPick,
  label,
  plane,
  trail = [],
  radar = false,
  reports = [],
  areas = [],
  bleed = false,
  flush = false,
}: {
  lines?: MapLine[]
  pins?: MapPin[]
  center?: Spot
  zoom?: number
  height?: number
  onPick?: (s: Spot) => void
  label: string
  plane?: MapPlane | null
  trail?: Spot[]
  radar?: boolean
  /** Pilot reports, drawn as soft glows (L13). */
  reports?: MapReport[]
  /** Weather advisories, shaded by how rough (DECISIONS.md 473). */
  areas?: MapArea[]
  /** Out of any card and edge to edge on a phone; as wide as the cards on a wider screen (L13). */
  bleed?: boolean
  /** Inside a card, edge to edge of it: no border or rounding of its own; the card's padding is taken back around it. */
  flush?: boolean
}) {
  const box = useRef<HTMLDivElement>(null)
  const map = useRef<MapLibreMap | null>(null)
  const markers = useRef<Marker[]>([])
  const planeMarker = useRef<Marker | null>(null)
  const lib = useRef<typeof import('maplibre-gl') | null>(null)
  const pick = useRef(onPick)
  const [state, setState] = useState<'loading' | 'ready' | 'failed'>('loading')
  const data = JSON.stringify({ lines, pins })
  const drawn = useRef(data)
  const trailKey = JSON.stringify(trail)
  const trailDrawn = useRef(trailKey)
  const radarOn = useRef(radar)
  const reportsKey = JSON.stringify(reports)
  const reportsDrawn = useRef(reportsKey)
  const areasKey = JSON.stringify(areas)
  const areasDrawn = useRef(areasKey)
  const start = useRef({ center, zoom })

  useEffect(() => {
    pick.current = onPick
    drawn.current = data
    trailDrawn.current = trailKey
    radarOn.current = radar
    reportsDrawn.current = reportsKey
    areasDrawn.current = areasKey
  }, [onPick, data, trailKey, radar, reportsKey, areasKey])

  // Make the map once; it follows the app's light or dark theme.
  useEffect(() => {
    const life = { gone: false }
    let observer: MutationObserver | null = null
    const cleanups: (() => void)[] = []
    // The worker is its own file; MapLibre is told where the build put it.
    Promise.all([import('maplibre-gl'), import('maplibre-gl/dist/maplibre-gl-worker.mjs?url'), import('maplibre-gl/dist/maplibre-gl.css')])
      .then(([m, worker]) => {
        if (life.gone || !box.current) return
        if (m.getWorkerUrl() !== worker.default) m.setWorkerUrl(worker.default)
        lib.current = m
        let dark = isDark()
        const created = new m.Map({
          container: box.current,
          style: STYLE,
          center: start.current.center ? [start.current.center.lon, start.current.center.lat] : [-104.67, 39.86],
          zoom: start.current.zoom ?? 4,
          // The credit is a small line on the map instead of the "i" button (DECISIONS.md 455).
          attributionControl: false,
          cooperativeGestures: true,
        })
        created.addControl(new m.NavigationControl({ showCompass: true, visualizePitch: false }), 'top-right')
        created.on('click', (e) => pick.current?.({ lat: +e.lngLat.lat.toFixed(5), lon: +e.lngLat.lng.toFixed(5) }))
        // Only a map that never loaded has failed: a slow radar or map tile later leaves the map up.
        let loaded = false
        created.on('error', () => {
          if (!loaded && !created.isStyleLoaded()) setState('failed')
        })
        created.on('style.load', () => {
          // Again after a theme change, which swaps the style and its layers.
          if (dark) {
            darken(created)
            midnight(created)
          }
          // State and province borders at every zoom (DECISIONS.md 452): the style only draws them from zoom 5, dotted.
          if (created.getLayer('boundary_3'))
            try {
              created.setLayerZoomRange('boundary_3', 0, 24)
              created.setPaintProperty('boundary_3', 'line-dasharray', [3, 2], { validate: false })
              created.setPaintProperty('boundary_3', 'line-width', ['interpolate', ['linear'], ['zoom'], 3, 0.8, 7, 1.2, 11, 2], { validate: false })
            } catch {
              // a style without it
            }
          // No parks or forests (L13): their green fills and dotted outlines read like weather on a flight's map.
          for (const layer of created.getStyle().layers ?? [])
            if (/park/i.test(layer.id))
              try {
                created.setLayoutProperty(layer.id, 'visibility', 'none')
              } catch {
                // a layer the style dropped
              }
          if (!created.getSource('radar')) {
            created.addSource('radar', { type: 'raster', tiles: [RADAR], tileSize: 256, attribution: 'Radar: Iowa Environmental Mesonet' })
            created.addLayer({ id: 'radar', type: 'raster', source: 'radar', paint: { 'raster-opacity': 0.6 }, layout: { visibility: radarOn.current ? 'visible' : 'none' } })
          }
          if (!created.getSource('reports')) {
            // Pilot reports: a small solid dot each, no outline (DECISIONS.md 452).
            created.addSource('reports', { type: 'geojson', data: reportData([]) })
            created.addLayer({
              id: 'reports',
              type: 'circle',
              source: 'reports',
              paint: {
                'circle-color': REPORT_COLOR as never,
                'circle-radius': ['interpolate', ['linear'], ['zoom'], 3, 3.5, 6, 5, 9, 7],
                'circle-opacity': ['get', 'opacity'],
              },
            })
          }
          if (!created.getSource('legs')) {
            created.addSource('legs', { type: 'geojson', data: lineData([]) })
            created.addLayer({
              id: 'legs',
              type: 'line',
              source: 'legs',
              layout: { 'line-cap': 'round', 'line-join': 'round' },
              paint: {
                'line-color': ['match', ['get', 'kind'], 'other', GRAY, 'plan', GRAY, BLUE],
                'line-width': ['match', ['get', 'kind'], 'today', 3.5, 'other', 2.5, 'plan', 2.5, ['get', 'width']],
                'line-dasharray': ['match', ['get', 'kind'], 'plan', ['literal', [1.5, 2]], ['literal', [1, 0]]],
                'line-opacity': 0.95,
              },
            })
            created.addSource('trail', { type: 'geojson', data: trailData([]) })
            created.addLayer({
              id: 'trail',
              type: 'line',
              source: 'trail',
              layout: { 'line-cap': 'round', 'line-join': 'round' },
              paint: { 'line-color': BLUE, 'line-width': 3.5, 'line-opacity': 0.95 },
            })
          }
          ;(created.getSource('legs') as GeoJSONSource).setData(lineData((JSON.parse(drawn.current) as { lines: MapLine[] }).lines))
          ;(created.getSource('trail') as GeoJSONSource).setData(trailData(JSON.parse(trailDrawn.current) as Spot[]))
          ;(created.getSource('reports') as GeoJSONSource).setData(reportData(JSON.parse(reportsDrawn.current) as MapReport[]))
          drawAreas(created, JSON.parse(areasDrawn.current) as MapArea[])
          loaded = true
          setState('ready')
        })
        map.current = created
        // A map that came up empty (DECISIONS.md 455): only its background, because its map tiles didn't arrive. Each time it
        // settles, and when the app or the map comes back into view, it checks for map features and asks for the tiles
        // again (the whole map, after a few tries).
        let tries = 0
        const check = () => {
          if (life.gone || !loaded || document.hidden || !box.current?.isConnected) return
          created.resize()
          const base = Object.entries(created.getStyle().sources ?? {}).filter(([, src]) => src.type === 'vector').map(([id]) => id)
          if (base.length === 0 || created.queryRenderedFeatures().some((x) => base.includes(x.source))) {
            tries = 0
            return
          }
          tries++
          if (tries > 4) return
          if (tries === 4) created.setStyle(STYLE, { diff: false })
          else for (const id of [...base, 'radar']) if (created.getSource(id)) created.refreshTiles(id)
        }
        created.on('idle', () => window.setTimeout(check, 1500))
        const onShow = () => {
          if (!document.hidden) window.setTimeout(check, 800)
        }
        document.addEventListener('visibilitychange', onShow)
        const seen = new IntersectionObserver((entries) => entries.some((e) => e.isIntersecting) && window.setTimeout(check, 800))
        seen.observe(box.current)
        cleanups.push(() => {
          document.removeEventListener('visibilitychange', onShow)
          seen.disconnect()
        })
        // The theme can change while the map is open.
        observer = new MutationObserver(() => {
          if (isDark() === dark) return
          dark = isDark()
          // The style again, then darkened (or not) when it loads.
          created.setStyle(STYLE, { diff: false })
        })
        observer.observe(document.documentElement, { attributes: true, attributeFilter: ['class'] })
      })
      .catch(() => setState('failed'))
    return () => {
      life.gone = true
      observer?.disconnect()
      cleanups.forEach((c) => c())
      markers.current.forEach((mk) => mk.remove())
      markers.current = []
      planeMarker.current?.remove()
      planeMarker.current = null
      map.current?.remove()
      map.current = null
    }
    // Made once; what's drawn follows below.
  }, [])

  // Draw the lines and pins, and fit them in view.
  useEffect(() => {
    const m = map.current
    const L = lib.current
    if (!m || !L || state !== 'ready') return
    const { lines: ls, pins: ps } = JSON.parse(data) as { lines: MapLine[]; pins: MapPin[] }
    ;(m.getSource('legs') as GeoJSONSource | undefined)?.setData(lineData(ls))
    markers.current.forEach((mk) => mk.remove())
    markers.current = ps.map((p) =>
      new L.Marker({ element: pinElement(p, (href) => (window.location.hash = href.replace(/^#/, ''))), anchor: p.kind === 'hotel' || p.kind === 'place' ? 'bottom' : 'center' }).setLngLat([p.at.lon, p.at.lat]).addTo(m),
    )
    const spots = [...ps.map((p) => p.at), ...ls.flatMap((l) => [l.from, l.to])]
    m.resize() // the box may have changed size since the map was made
    if (center && zoom) return
    if (spots.length === 1) m.jumpTo({ center: [spots[0].lon, spots[0].lat], zoom: zoom ?? 13 })
    else if (spots.length > 1) {
      const b = new L.LngLatBounds()
      spots.forEach((s) => b.extend([s.lon, s.lat]))
      m.fitBounds(b, { padding: 36, maxZoom: 14, duration: 0 })
    }
  }, [data, state, center, zoom])

  // The trail and the radar change without moving the map.
  useEffect(() => {
    const m = map.current
    if (!m || state !== 'ready') return
    ;(m.getSource('trail') as GeoJSONSource | undefined)?.setData(trailData(JSON.parse(trailKey) as Spot[]))
  }, [trailKey, state])
  useEffect(() => {
    const m = map.current
    if (!m || state !== 'ready') return
    ;(m.getSource('reports') as GeoJSONSource | undefined)?.setData(reportData(JSON.parse(reportsKey) as MapReport[]))
  }, [reportsKey, state])
  useEffect(() => {
    const m = map.current
    if (!m || state !== 'ready') return
    drawAreas(m, JSON.parse(areasKey) as MapArea[])
  }, [areasKey, state])
  useEffect(() => {
    const m = map.current
    if (!m || state !== 'ready' || !m.getLayer('radar')) return
    m.setLayoutProperty('radar', 'visibility', radar ? 'visible' : 'none')
  }, [radar, state])

  // The plane: one marker, moved and turned in place.
  const planeAt = plane ? `${plane.at.lat},${plane.at.lon},${plane.track ?? 0},${plane.label}` : ''
  useEffect(() => {
    const m = map.current
    const L = lib.current
    if (!m || !L || state !== 'ready') return
    if (!planeAt) {
      planeMarker.current?.remove()
      planeMarker.current = null
      return
    }
    const [lat, lon, track, ...name] = planeAt.split(',')
    if (!planeMarker.current) {
      const el = document.createElement('div')
      el.className = 'text-accent drop-shadow'
      el.innerHTML =
        '<svg viewBox="0 0 24 24" width="30" height="30" fill="currentColor" stroke="#fff" stroke-width="1"><path d="M12 2c.8 0 1.4.7 1.4 1.6v5.3l7.6 4.6v2l-7.6-2.4v4.6l2.2 1.7v1.6L12 20l-3.6 1v-1.6l2.2-1.7v-4.6L3 15.5v-2l7.6-4.6V3.6C10.6 2.7 11.2 2 12 2z"/></svg>'
      planeMarker.current = new L.Marker({ element: el, anchor: 'center', rotationAlignment: 'map' }).setLngLat([+lon, +lat]).addTo(m)
    }
    planeMarker.current.setLngLat([+lon, +lat]).setRotation(+track)
    planeMarker.current.getElement().setAttribute('aria-label', name.join(','))
  }, [planeAt, state])

  return (
    <div
      className={
        flush ? 'relative overflow-hidden' : bleed ? 'relative -mx-5 overflow-hidden min-[488px]:mx-0 min-[488px]:rounded-3xl' : 'relative overflow-hidden rounded-3xl neu'
      }
      style={{ height }}
    >
      <div ref={box} className="h-full w-full" role="region" aria-label={label} />
      {/* The map data's credit, which its license asks for: small, in a corner. */}
      <span className="pointer-events-none absolute bottom-1 left-2 text-[9px] text-ink-soft/70">
        © OpenMapTiles © OpenStreetMap{radar ? ' · Radar IEM' : ''}
      </span>
      {state !== 'ready' && (
        <div className="absolute inset-0 flex items-center justify-center px-6 text-center text-xs text-ink-soft">
          {state === 'failed' ? 'The map needs a connection. Everything else here works without it.' : 'Loading the map…'}
        </div>
      )}
    </div>
  )
}
